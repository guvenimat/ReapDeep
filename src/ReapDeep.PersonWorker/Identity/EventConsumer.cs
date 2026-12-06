using System.Text;
using Confluent.Kafka;
using Npgsql;
using ReapDeep.Kafka;
using ReapDeep.PersonWorker.Groups;
using ReapDeep.ServiceDefaults;

namespace ReapDeep.PersonWorker.Identity;

public sealed class EventConsumer(IdentityOptions options, KafkaSettings kafka, IdentityResolver resolver, GroupResolver groupResolver,
    DeadLetterProducer deadLetters, ILogger<EventConsumer> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct) =>
        Task.Factory.StartNew(() => Run(ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    void Run(CancellationToken ct)
    {
        using var consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig
        {
            GroupId = kafka.ConsumerGroup("person-worker"),
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = true,
            EnableAutoOffsetStore = false,
        }.ConnectConsumer(kafka))
        .SetErrorHandler((_, e) => log.LogWarning("Kafka: {Reason}", e.Reason))
        .Build();

        consumer.Subscribe(kafka.Topic(KafkaSettings.EventsTopic));
        var lagDueAt = 0L;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Heartbeat.Beat();
                if (Environment.TickCount64 >= lagDueAt)
                {
                    lagDueAt = Environment.TickCount64 + options.LagIntervalMilliseconds;
                    IdentityMetrics.SetConsumerLag(IdentityMetrics.ConsumerLag(consumer));
                }
                if (consumer.Consume(TimeSpan.FromSeconds(1)) is not { } first) continue;
                var batch = Collect(consumer, first);
                ProcessBatch(batch, ct);
                foreach (var result in batch) consumer.StoreOffset(result);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            consumer.Close();
        }
    }

    List<ConsumeResult<Ignore, byte[]>> Collect(IConsumer<Ignore, byte[]> consumer, ConsumeResult<Ignore, byte[]> first)
    {
        var batch = new List<ConsumeResult<Ignore, byte[]>> { first };
        var started = Environment.TickCount64;
        while (batch.Count < options.BatchMaxMessages && Environment.TickCount64 - started < options.BatchMaxWaitMilliseconds)
        {
            if (consumer.Consume(TimeSpan.Zero) is not { } next) break;
            batch.Add(next);
        }
        return batch;
    }

    static IdentityEvent? Classify(byte[] message, out MessageKind kind)
    {
        if (GroupIdentifyEvent.MayBeRelevant(message))
        {
            kind = MessageKind.Single;
            return null;
        }
        if (!IdentityEvent.MayBeRelevant(message))
        {
            kind = MessageKind.Ignored;
            return null;
        }
        if (IdentityEvent.Parse(message) is not { } e)
        {
            kind = MessageKind.Single;
            return null;
        }
        if (!e.HasWork)
        {
            kind = MessageKind.Ignored;
            return null;
        }
        kind = MessageKind.Identity;
        return e;
    }

    void ProcessBatch(List<ConsumeResult<Ignore, byte[]>> batch, CancellationToken ct)
    {
        var kinds = new MessageKind[batch.Count];
        var identities = new IdentityEvent?[batch.Count];
        for (var i = 0; i < batch.Count; i++) identities[i] = Classify(batch[i].Message.Value, out kinds[i]);

        foreach (var segment in IdentityBatch.Segments(kinds))
        {
            if (!segment.Shared)
            {
                Handle(batch[segment.Start], ct);
                continue;
            }

            var events = new List<IdentityEvent>(segment.Count);
            var results = new List<ConsumeResult<Ignore, byte[]>>(segment.Count);
            for (var i = segment.Start; i < segment.Start + segment.Count; i++)
            {
                if (identities[i] is not { } e) continue;
                events.Add(e);
                results.Add(batch[i]);
            }
            ApplyShared(events, results, ct);
        }
    }

    void ApplyShared(List<IdentityEvent> events, List<ConsumeResult<Ignore, byte[]>> results, CancellationToken ct)
    {
        try
        {
            resolver.ApplyBatchAsync(events, ct).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "Identity batch of {Count} events failed, falling back to single event processing", events.Count);
            for (var i = 0; i < events.Count; i++) Handle(results[i], ct);
        }
    }

    public enum Failure { Retry, DeadLetter, Stop }

    public static Failure Classify(Exception ex, bool cancellationRequested) => ex switch
    {
        _ when cancellationRequested => Failure.Stop,
        NpgsqlException { IsTransient: true } or TimeoutException or OperationCanceledException => Failure.Retry,
        _ => Failure.DeadLetter,
    };

    void Handle(ConsumeResult<Ignore, byte[]> result, CancellationToken ct)
    {
        var message = result.Message.Value;
        if (GroupIdentifyEvent.MayBeRelevant(message))
        {
            if (GroupIdentifyEvent.Parse(message) is not { } group)
            {
                log.LogError("Unparseable group identify event moved to the dead letter topic: {Value}", Encoding.UTF8.GetString(message));
                deadLetters.Send(result, "group", "The group identify event could not be parsed", ct);
                return;
            }
            Process(result, ct, () => groupResolver.ProcessAsync(group, ct), "group", group.GroupType, group.GroupKey);
            return;
        }
        if (!IdentityEvent.MayBeRelevant(message)) return;
        if (IdentityEvent.Parse(message) is not { } e)
        {
            log.LogError("Unparseable event moved to the dead letter topic: {Value}", Encoding.UTF8.GetString(message));
            deadLetters.Send(result, "unparseable", "The event could not be parsed", ct);
            return;
        }
        if (!e.HasWork) return;
        Process(result, ct, () => resolver.ProcessAsync(e, ct), "identity", e.DistinctId, e.AnonId);
    }

    void Process(ConsumeResult<Ignore, byte[]> result, CancellationToken ct, Func<Task> action, string kind, string id, string? anon)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action().GetAwaiter().GetResult();
                return;
            }
            catch (Exception ex)
            {
                switch (Classify(ex, ct.IsCancellationRequested))
                {
                    case Failure.Stop:
                        ct.ThrowIfCancellationRequested();
                        throw;
                    case Failure.Retry:
                        var delay = TimeSpan.FromSeconds(Math.Min(options.MaxRetryDelaySeconds, Math.Pow(2, attempt)));
                        log.LogError(ex, "Failed to resolve {Kind} ({Id} {Anon}), retrying in {Delay}s", kind, id, anon, delay.TotalSeconds);
                        ct.WaitHandle.WaitOne(delay);
                        ct.ThrowIfCancellationRequested();
                        break;
                    default:
                        log.LogError(ex, "Failed to resolve {Kind}, event moved to the dead letter topic: {Id} anon={Anon}", kind, id, anon);
                        deadLetters.Send(result, kind, ex.Message, ct);
                        return;
                }
            }
        }
    }
}
