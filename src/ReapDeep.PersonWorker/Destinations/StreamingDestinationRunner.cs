using System.Text.Json;
using Confluent.Kafka;
using ReapDeep.Destinations;
using ReapDeep.Kafka;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class StreamingDestinationRunner : IDestinationRunner
{
    readonly DestinationRepository.DestinationRecord _destination;
    readonly DestinationRepository _repository;
    readonly DestinationSettingsReader _reader;
    readonly DestinationsOptions _options;
    readonly KafkaSettings _kafka;
    readonly ILogger _log;
    readonly Dictionary<TopicPartition, Offset> _offsets = [];
    readonly List<DestinationEvent> _batch = [];
    IDestinationDelivery? _delivery;
    IConsumer<Ignore, byte[]>? _consumer;
    long _batchBytes;
    DateTime? _batchStartedAt;
    DateTime? _firstFailure;
    DateTime _lastParseWarningAt;
    int _firstPartition;
    long _firstOffset;

    public StreamingDestinationRunner(DestinationRepository.DestinationRecord destination, DestinationRepository repository,
        DestinationSettingsReader reader, DestinationsOptions options, KafkaSettings kafka, ILogger log)
    {
        _destination = destination;
        _repository = repository;
        _reader = reader;
        _options = options;
        _kafka = kafka;
        _log = log;
    }

    public long DestinationId => _destination.Id;

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            _delivery = DestinationDeliveryFactory.Create(_destination, _reader, _options);
            _consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig
            {
                GroupId = _kafka.ConsumerGroup($"destination-{_destination.Id}"),
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = false,
                EnableAutoOffsetStore = false,
            }.ConnectConsumer(_kafka))
            .SetErrorHandler((_, e) => _log.LogWarning("Destination {Destination}: Kafka: {Reason}", _destination.Id, e.Reason))
            .SetPartitionsAssignedHandler(StartOffsets)
            .Build();
            _consumer.Subscribe(_kafka.Topic(KafkaSettings.EventsTopic));
            await ConsumeLoopAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Destination {Destination}: runner failed", _destination.Id);
            await _repository.SetFailingAsync(_destination.Id, ex.Message, DateTime.UtcNow, CancellationToken.None);
        }
    }

    IEnumerable<TopicPartitionOffset> StartOffsets(IConsumer<Ignore, byte[]> consumer, List<TopicPartition> partitions)
    {
        var committed = consumer.Committed(partitions, TimeSpan.FromSeconds(10)).ToDictionary(c => c.TopicPartition, c => c.Offset);
        var uncommitted = DestinationStartOffsets.Uncommitted(partitions, committed);
        if (uncommitted.Count == 0) return partitions.Select(p => new TopicPartitionOffset(p, committed[p])).ToList();
        var target = new Timestamp(DestinationStartOffsets.Target(_destination.CreatedAt), TimestampType.CreateTime);
        var atCreation = consumer.OffsetsForTimes(uncommitted.Select(p => new TopicPartitionTimestamp(p, target)), TimeSpan.FromSeconds(10))
            .ToDictionary(o => o.TopicPartition, o => o.Offset);
        _log.LogInformation("Destination {Destination}: starting from events at or after {Target}", _destination.Id, target.UtcDateTime);
        var offsets = new List<TopicPartitionOffset>(partitions.Count);
        foreach (var partition in partitions)
        {
            var offset = atCreation.TryGetValue(partition, out var created) ? created : committed[partition];
            offsets.Add(new TopicPartitionOffset(partition, offset));
        }
        return offsets;
    }

    async Task ConsumeLoopAsync(CancellationToken ct)
    {
        var skippedSince = DateTime.MinValue;
        _firstFailure = _destination.FailingSince;
        while (!ct.IsCancellationRequested)
        {
            if (_batch.Count > 0 && ShouldFlush())
            {
                if (!await DeliverAsync(ct)) return;
                continue;
            }

            ConsumeResult<Ignore, byte[]>? result;
            try
            {
                result = _consumer!.Consume(TimeSpan.FromMilliseconds(200));
            }
            catch (ConsumeException ex)
            {
                if (DestinationKafkaProducer.IsRetryable(ex))
                {
                    _log.LogWarning(ex, "Destination {Destination}: Kafka consume failed; retrying", _destination.Id);
                    continue;
                }
                await _repository.SetFailingAsync(_destination.Id, ex.Message, DateTime.UtcNow, ct);
                return;
            }

            if (result is null)
            {
                if (_batch.Count == 0 && _offsets.Count > 0 && (DateTime.UtcNow - skippedSince).TotalSeconds >= 1)
                {
                    await CommitAsync(ct);
                    skippedSince = DateTime.MinValue;
                }
                continue;
            }

            var parsed = DestinationEvent.TryParse(result.Message.Value);
            if (parsed is null)
            {
                _offsets[result.TopicPartition] = result.Offset + 1;
                if (DateTime.UtcNow - _lastParseWarningAt >= TimeSpan.FromMinutes(1))
                {
                    _lastParseWarningAt = DateTime.UtcNow;
                    _log.LogWarning("Destination {Destination}: skipping an unparsable event at {Topic}/{Partition}/{Offset}",
                        _destination.Id, result.Topic, result.Partition.Value, result.Offset.Value);
                }
                if (_batch.Count == 0) skippedSince = skippedSince == DateTime.MinValue ? DateTime.UtcNow : skippedSince;
                continue;
            }

            _offsets[result.TopicPartition] = result.Offset + 1;
            if (parsed.ProjectId != _destination.ProjectId ||
                parsed.InsertedAt < _destination.CreatedAt ||
                (_destination.EventNames is { Length: > 0 } names && !names.Contains(parsed.EventName, StringComparer.Ordinal)))
            {
                if (_batch.Count == 0) skippedSince = skippedSince == DateTime.MinValue ? DateTime.UtcNow : skippedSince;
                continue;
            }

            if (_batch.Count == 0)
            {
                skippedSince = DateTime.MinValue;
                _batchStartedAt = DateTime.UtcNow;
                _firstPartition = result.TopicPartition.Partition.Value;
                _firstOffset = result.Offset.Value;
            }
            _batch.Add(parsed);
            _batchBytes += parsed.Raw.Length;
        }
    }

    bool ShouldFlush() =>
        _batch.Count >= _options.WebhookBatchEvents ||
        _batchBytes >= _options.WebhookBatchBytes ||
        (_batchStartedAt is { } started && DateTime.UtcNow - started >= TimeSpan.FromSeconds(_options.WebhookFlushSeconds));

    async Task<bool> DeliverAsync(CancellationToken ct)
    {
        if (!await _repository.IsActiveAsync(_destination.Id, _destination.ProjectId, ct)) return false;
        var deliveryId = DestinationDeliveryId.Create(_destination.Id, _firstPartition, _firstOffset);
        var attempt = 1;
        while (true)
        {
            var outcome = await _delivery!.DeliverAsync(_batch, deliveryId, attempt, ct);
            if (outcome.Success)
            {
                await _repository.RecordDeliveredAsync(_destination.Id, _batch.Count, DateTime.UtcNow, ct);
                if (!await CommitAsync(ct)) return false;
                _batch.Clear();
                _batchBytes = 0;
                _batchStartedAt = null;
                _firstFailure = null;
                return true;
            }

            var now = DateTime.UtcNow;
            _firstFailure ??= now;
            if (!outcome.Retryable || now - _firstFailure >= TimeSpan.FromMinutes(_options.FailurePauseMinutes))
            {
                await _repository.SetFailingAsync(_destination.Id, outcome.Error ?? "Destination delivery failed", now, ct);
                return false;
            }

            await _repository.RecordTransientAsync(_destination.Id, outcome.Error ?? "Destination delivery failed", _firstFailure.Value, now, ct);
            var delay = DestinationRetry.Delay(attempt, outcome.RetryAfter, _options.RetryMaxSeconds);
            _log.LogWarning("Destination {Destination}: delivery failed ({Error}); retrying in {Delay}s", _destination.Id, outcome.Error,
                delay.TotalSeconds);
            if (_consumer!.Assignment.Count > 0) _consumer.Pause(_consumer.Assignment);
            var until = DateTime.UtcNow + delay;
            while (DateTime.UtcNow < until && !ct.IsCancellationRequested)
            {
                try { _consumer.Consume(TimeSpan.FromMilliseconds(100)); }
                catch (ConsumeException) { }
            }
            if (_consumer.Assignment.Count > 0) _consumer.Resume(_consumer.Assignment);
            if (ct.IsCancellationRequested) return false;
            attempt++;
        }
    }

    async Task<bool> CommitAsync(CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                _consumer!.Commit(_offsets.Select(pair => new TopicPartitionOffset(pair.Key, pair.Value)));
                _offsets.Clear();
                return true;
            }
            catch (KafkaException ex) when (DestinationKafkaProducer.IsRetryable(ex) && attempt < 3)
            {
                _log.LogWarning(ex, "Destination {Destination}: commit failed; retrying", _destination.Id);
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
            catch (KafkaException ex)
            {
                await _repository.SetFailingAsync(_destination.Id, ex.Message, DateTime.UtcNow, ct);
                return false;
            }
        }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        if (_consumer is not null)
        {
            try { _consumer.Close(); } catch (KafkaException) { }
            _consumer.Dispose();
        }
        if (_delivery is not null) await _delivery.DisposeAsync();
    }
}
