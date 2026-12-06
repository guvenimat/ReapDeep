using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace ReapDeep.QueryApi.Sso;

public static class SamlRequest
{
    public const string HttpPostBinding = "urn:oasis:names:tc:SAML:2.0:bindings:HTTP-POST";

    public static string BuildAuthnRequest(string spEntityId, string acsUrl, string destination, string requestId, DateTimeOffset now)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, Settings()))
        {
            writer.WriteStartElement("samlp", "AuthnRequest", SamlResponseValidator.ProtocolNamespace);
            writer.WriteAttributeString("xmlns", "saml", null, SamlResponseValidator.AssertionNamespace);
            writer.WriteAttributeString("Version", "2.0");
            writer.WriteAttributeString("ID", requestId);
            writer.WriteAttributeString("IssueInstant", Stamp(now));
            writer.WriteAttributeString("Destination", destination);
            writer.WriteAttributeString("AssertionConsumerServiceURL", acsUrl);
            writer.WriteAttributeString("ProtocolBinding", HttpPostBinding);
            writer.WriteStartElement("saml", "Issuer", SamlResponseValidator.AssertionNamespace);
            writer.WriteString(spEntityId);
            writer.WriteEndElement();
            writer.WriteStartElement("samlp", "NameIDPolicy", SamlResponseValidator.ProtocolNamespace);
            writer.WriteAttributeString("Format", SamlResponseValidator.EmailNameIdFormat);
            writer.WriteAttributeString("AllowCreate", "true");
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static string Encode(string xml)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(Encoding.UTF8.GetBytes(xml));
        }
        return Convert.ToBase64String(buffer.ToArray());
    }

    public static string Decode(string encoded)
    {
        using var input = new MemoryStream(Convert.FromBase64String(encoded));
        using var deflate = new DeflateStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflate.CopyTo(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    public static string RedirectUrl(string idpSsoUrl, string encodedRequest, string relayState)
    {
        var separator = idpSsoUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return idpSsoUrl + separator + "SAMLRequest=" + Uri.EscapeDataString(encodedRequest) +
               "&RelayState=" + Uri.EscapeDataString(relayState);
    }

    static XmlWriterSettings Settings() => new()
    {
        Encoding = new UTF8Encoding(false),
        OmitXmlDeclaration = true,
    };

    static string Stamp(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}

public static class SamlMetadata
{
    public static string Build(string entityId, string acsUrl)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            OmitXmlDeclaration = false,
            Indent = true,
        }))
        {
            writer.WriteStartElement("EntityDescriptor", "urn:oasis:names:tc:SAML:2.0:metadata");
            writer.WriteAttributeString("entityID", entityId);
            writer.WriteStartElement("SPSSODescriptor", "urn:oasis:names:tc:SAML:2.0:metadata");
            writer.WriteAttributeString("protocolSupportEnumeration", SamlResponseValidator.ProtocolNamespace);
            writer.WriteAttributeString("AuthnRequestsSigned", "false");
            writer.WriteAttributeString("WantAssertionsSigned", "true");
            writer.WriteStartElement("NameIDFormat", "urn:oasis:names:tc:SAML:2.0:metadata");
            writer.WriteString(SamlResponseValidator.EmailNameIdFormat);
            writer.WriteEndElement();
            writer.WriteStartElement("AssertionConsumerService", "urn:oasis:names:tc:SAML:2.0:metadata");
            writer.WriteAttributeString("Binding", SamlRequest.HttpPostBinding);
            writer.WriteAttributeString("Location", acsUrl);
            writer.WriteAttributeString("index", "0");
            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
