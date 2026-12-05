using System.Text.Json;
using ReapDeep.Destinations;

namespace ReapDeep.PersonWorker.Destinations;

public sealed class DestinationSettingsReader
{
    readonly SecretBox? _secretBox;

    public DestinationSettingsReader(DestinationsOptions options)
    {
        _secretBox = string.IsNullOrWhiteSpace(options.EncryptionKey) ? null : new SecretBox(options.EncryptionKey);
    }

    public DestinationSecrets ReadSecrets(DestinationRepository.DestinationRecord destination)
    {
        if (string.IsNullOrWhiteSpace(destination.SecretCiphertext)) throw new InvalidOperationException("The destination has no secrets");
        if (_secretBox is null) throw new InvalidOperationException("The destinations encryption key is not configured");
        var json = _secretBox.Decrypt(destination.SecretCiphertext);
        return JsonSerializer.Deserialize(json, DestinationJsonContext.Default.DestinationSecrets) ??
               throw new InvalidOperationException("The destination secrets are empty");
    }

    public JsonElement Config(DestinationRepository.DestinationRecord destination) =>
        JsonDocument.Parse(destination.ConfigJson).RootElement.Clone();
}
