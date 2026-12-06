using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.Xml;

namespace ReapDeep.QueryApi.Sso;

public sealed class SamlSha256 : SHA256
{
    private readonly MemoryStream _buffer = new();

    public SamlSha256()
    {
        HashSizeValue = 256;
    }

    public override void Initialize()
    {
        _buffer.SetLength(0);
        _buffer.Position = 0;
    }

    protected override void HashCore(byte[] array, int ibStart, int cbSize)
    {
        _buffer.Write(array, ibStart, cbSize);
    }

    protected override byte[] HashFinal()
    {
        return SHA256.HashData(_buffer.ToArray());
    }
}

public static class SamlCrypto
{
    static readonly bool Registered = Register();

    public static void EnsureRegistered()
    {
        _ = Registered;
    }

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(SamlSha256))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(RSAPKCS1SignatureFormatter))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor, typeof(RSAPKCS1SignatureDeformatter))]
    static bool Register()
    {
        CryptoConfig.AddAlgorithm(typeof(SamlSha256), SignedXml.XmlDsigSHA256Url);
        CryptoConfig.AddAlgorithm(typeof(RSAPKCS1SignatureFormatter), typeof(RSAPKCS1SignatureFormatter).AssemblyQualifiedName!);
        CryptoConfig.AddAlgorithm(typeof(RSAPKCS1SignatureDeformatter), typeof(RSAPKCS1SignatureDeformatter).AssemblyQualifiedName!);
        return true;
    }
}
