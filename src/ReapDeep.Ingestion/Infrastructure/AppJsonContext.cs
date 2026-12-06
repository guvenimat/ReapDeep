using System.Text.Json.Serialization;
using ReapDeep.Ingestion.Capture;

namespace ReapDeep.Ingestion.Infrastructure;

[JsonSerializable(typeof(CaptureRequest))]
[JsonSerializable(typeof(ReapDeep.Ingestion.Replay.ReplayRequest))]
[JsonSerializable(typeof(CaptureResponse))]
[JsonSerializable(typeof(ErrorResponse))]
[JsonSerializable(typeof(WrongRegionResponse))]
[JsonSerializable(typeof(string))]
internal partial class AppJsonContext : JsonSerializerContext;
