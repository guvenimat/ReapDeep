using System.Net;
using System.Net.Http;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

namespace ReapDeep.Destinations;

public sealed class DestinationS3Client : IDisposable
{
    const long MultipartThresholdBytes = 64L * 1024 * 1024;
    const int PartSizeBytes = 8 * 1024 * 1024;

    readonly AmazonS3Client _client;
    readonly string _bucket;

    public DestinationS3Client(S3Config config, DestinationSecrets secrets, bool allowPrivateTargets)
    {
        _bucket = config.Bucket;
        var s3 = new AmazonS3Config
        {
            ForcePathStyle = config.ForcePathStyle,
            AuthenticationRegion = config.Region,
            Timeout = TimeSpan.FromSeconds(120),
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        if (!string.IsNullOrWhiteSpace(config.Endpoint))
        {
            s3.ServiceURL = config.Endpoint;
            s3.UseHttp = config.Endpoint.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
            s3.HttpClientFactory = new GuardedS3HttpClientFactory(allowPrivateTargets);
        }
        _client = new AmazonS3Client(new BasicAWSCredentials(secrets.AccessKey, secrets.SecretKey), s3);
    }

    public async Task PutFileAsync(string key, string path, string contentType, CancellationToken ct)
    {
        var length = new FileInfo(path).Length;
        if (length <= MultipartThresholdBytes)
        {
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _bucket,
                Key = key,
                FilePath = path,
                ContentType = contentType,
            }, ct);
            return;
        }

        var initiated = await _client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
        {
            BucketName = _bucket,
            Key = key,
            ContentType = contentType,
        }, ct);
        var parts = new List<PartETag>();
        try
        {
            await using var stream = File.OpenRead(path);
            var buffer = new byte[PartSizeBytes];
            var partNumber = 1;
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read == 0) break;
                using var input = new MemoryStream(buffer, 0, read, writable: false);
                var uploaded = await _client.UploadPartAsync(new UploadPartRequest
                {
                    BucketName = _bucket,
                    Key = key,
                    UploadId = initiated.UploadId,
                    PartNumber = partNumber,
                    InputStream = input,
                    PartSize = read,
                }, ct);
                parts.Add(new PartETag(partNumber, uploaded.ETag));
                partNumber++;
            }
            await _client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
            {
                BucketName = _bucket,
                Key = key,
                UploadId = initiated.UploadId,
                PartETags = parts,
            }, ct);
        }
        catch
        {
            try
            {
                await _client.AbortMultipartUploadAsync(new AbortMultipartUploadRequest
                {
                    BucketName = _bucket,
                    Key = key,
                    UploadId = initiated.UploadId,
                }, CancellationToken.None);
            }
            catch (AmazonS3Exception)
            {
            }
            throw;
        }
    }

    public async Task PutBytesAsync(string key, ReadOnlyMemory<byte> data, string contentType, CancellationToken ct)
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = key,
            InputStream = stream,
            ContentType = contentType,
        }, ct);
    }

    public Task DeleteAsync(string key, CancellationToken ct) =>
        _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = key }, ct);

    public async Task TestAsync(string key, CancellationToken ct)
    {
        await PutBytesAsync(key, "reapdeep destination test"u8.ToArray(), "text/plain", ct);
        await DeleteAsync(key, ct);
    }

    public static bool IsRetryable(Exception ex) =>
        ex switch
        {
            AmazonS3Exception s3 => s3.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)s3.StatusCode >= 500,
            HttpRequestException => true,
            TimeoutException => true,
            TaskCanceledException => true,
            _ => false,
        };

    public void Dispose() => _client.Dispose();
}

sealed class GuardedS3HttpClientFactory(bool allowPrivate) : HttpClientFactory
{
    public override HttpClient CreateHttpClient(IClientConfig clientConfig) =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = WebhookGuard.GuardedConnectCallback(allowPrivate),
        })
        {
            Timeout = TimeSpan.FromSeconds(120),
        };

    public override bool UseSDKHttpClientCaching(IClientConfig clientConfig) => false;

    public override bool DisposeHttpClientsAfterUse(IClientConfig clientConfig) => true;
}

public static class S3ExportKey
{
    public static string Build(string? prefix, long projectId, DateOnly day, string extension)
    {
        var root = string.IsNullOrWhiteSpace(prefix) ? "" : prefix.Trim('/') + "/";
        return $"{root}project={projectId}/date={day:yyyy-MM-dd}/events.{extension}";
    }

    public static string TestKey(string? prefix, long projectId, Guid id)
    {
        var root = string.IsNullOrWhiteSpace(prefix) ? "" : prefix.Trim('/') + "/";
        return $"{root}project={projectId}/test/{id:N}.txt";
    }
}
