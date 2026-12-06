using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using ReapDeep.QueryApi.Auth;

namespace ReapDeep.QueryApi.Sso;

public enum SamlFailure
{
    None,
    DtdRejected,
    MalformedXml,
    RootNotResponse,
    WrongVersion,
    DestinationMissing,
    DestinationMismatch,
    ResponseInResponseToMismatch,
    StatusNotSuccess,
    ResponseIssuerMismatch,
    AssertionCountInvalid,
    EncryptedAssertion,
    SignatureMissing,
    SignatureReferenceInvalid,
    DuplicateId,
    AlgorithmNotAllowed,
    SignatureInvalid,
    AssertionIssuerMismatch,
    ConditionsInvalid,
    NotBeforeInFuture,
    NotOnOrAfterExpired,
    AudienceMismatch,
    SubjectConfirmationMissing,
    SubjectConfirmationMethodInvalid,
    RecipientMismatch,
    SubjectConfirmationInResponseToMismatch,
    SubjectConfirmationExpired,
    NameIdInvalid,
    EmailMissing,
    EmailInvalid,
    EmailAttributeInvalid,
    Replay,
}

public sealed record SamlAssertion(string AssertionId, string Subject, string Email, string? Name, DateTimeOffset NotOnOrAfter);

public sealed record SamlValidationResult(SamlFailure Failure, SamlAssertion? Assertion)
{
    public bool Succeeded => Failure == SamlFailure.None;

    public static SamlValidationResult Fail(SamlFailure failure) => new(failure, null);
}

public sealed record SamlValidationExpectations(string IdpEntityId, string SpEntityId, string AcsUrl, string RequestId,
    X509Certificate2 Certificate, DateTimeOffset Now, TimeSpan ClockSkew);

public static class SamlResponseValidator
{
    public const string ProtocolNamespace = "urn:oasis:names:tc:SAML:2.0:protocol";
    public const string AssertionNamespace = "urn:oasis:names:tc:SAML:2.0:assertion";
    public const string DsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    public const string EmailNameIdFormat = "urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress";
    public const string BearerConfirmation = "urn:oasis:names:tc:SAML:2.0:cm:bearer";
    public const string SuccessStatus = "urn:oasis:names:tc:SAML:2.0:status:Success";
    public const string ExclusiveC14N = "http://www.w3.org/2001/10/xml-exc-c14n#";
    public const string RsaSha256 = "http://www.w3.org/2001/04/xmldsig-more#rsa-sha256";
    public const string Sha256 = "http://www.w3.org/2001/04/xmlenc#sha256";
    public const string EnvelopedSignature = "http://www.w3.org/2000/09/xmldsig#enveloped-signature";
    const int MaxCharacters = 1_000_000;

    static readonly string[] EmailAttributes =
    [
        "email",
        "mail",
        "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress",
        "urn:oid:0.9.2342.19200300.100.1.3",
    ];

    public static SamlValidationResult Validate(byte[] xml, SamlValidationExpectations expected)
    {
        SamlCrypto.EnsureRegistered();
        if (xml.Length == 0) return SamlValidationResult.Fail(SamlFailure.MalformedXml);
        if (HasDoctype(xml)) return SamlValidationResult.Fail(SamlFailure.DtdRejected);

        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxCharacters,
            };
            using var reader = XmlReader.Create(new MemoryStream(xml, writable: false), settings);
            document.Load(reader);
        }
        catch (XmlException)
        {
            return SamlValidationResult.Fail(SamlFailure.MalformedXml);
        }

        var root = document.DocumentElement;
        if (root is not { LocalName: "Response", NamespaceURI: ProtocolNamespace }) return SamlValidationResult.Fail(SamlFailure.RootNotResponse);
        if (root.GetAttribute("Version") != "2.0") return SamlValidationResult.Fail(SamlFailure.WrongVersion);
        var destination = root.GetAttribute("Destination");
        if (destination.Length == 0) return SamlValidationResult.Fail(SamlFailure.DestinationMissing);
        if (!string.Equals(destination, expected.AcsUrl, StringComparison.Ordinal)) return SamlValidationResult.Fail(SamlFailure.DestinationMismatch);
        if (!string.Equals(root.GetAttribute("InResponseTo"), expected.RequestId, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.ResponseInResponseToMismatch);

        var statuses = Children(root, ProtocolNamespace, "Status");
        var statusCodes = statuses.Count == 1 ? Children(statuses[0], ProtocolNamespace, "StatusCode") : new List<XmlElement>();
        if (statusCodes.Count != 1 || !string.Equals(statusCodes[0].GetAttribute("Value"), SuccessStatus, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.StatusNotSuccess);

        var responseIssuers = Children(root, AssertionNamespace, "Issuer");
        if (responseIssuers.Count > 1 ||
            (responseIssuers.Count == 1 && !string.Equals(responseIssuers[0].InnerText.Trim(), expected.IdpEntityId, StringComparison.Ordinal)))
            return SamlValidationResult.Fail(SamlFailure.ResponseIssuerMismatch);

        if (document.GetElementsByTagName("EncryptedAssertion", AssertionNamespace).Count > 0 ||
            document.GetElementsByTagName("EncryptedAssertion", ProtocolNamespace).Count > 0)
            return SamlValidationResult.Fail(SamlFailure.EncryptedAssertion);

        var assertions = document.GetElementsByTagName("Assertion", AssertionNamespace);
        if (assertions.Count != 1 || assertions[0] is not XmlElement assertion || !ReferenceEquals(assertion.ParentNode, root))
            return SamlValidationResult.Fail(SamlFailure.AssertionCountInvalid);

        var assertionId = assertion.GetAttribute("ID");
        if (assertionId.Length == 0) return SamlValidationResult.Fail(SamlFailure.SignatureReferenceInvalid);

        var signatures = Children(assertion, DsigNamespace, "Signature");
        if (signatures.Count != 1) return SamlValidationResult.Fail(SamlFailure.SignatureMissing);
        var signature = signatures[0];

        var signedInfos = Children(signature, DsigNamespace, "SignedInfo");
        if (signedInfos.Count != 1) return SamlValidationResult.Fail(SamlFailure.SignatureReferenceInvalid);
        var signedInfo = signedInfos[0];
        var references = Children(signedInfo, DsigNamespace, "Reference");
        if (references.Count != 1) return SamlValidationResult.Fail(SamlFailure.SignatureReferenceInvalid);
        var reference = references[0];
        if (!string.Equals(reference.GetAttribute("URI"), "#" + assertionId, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.SignatureReferenceInvalid);

        foreach (var element in document.GetElementsByTagName("*").Cast<XmlElement>())
        {
            if (ReferenceEquals(element, assertion)) continue;
            if (HasIdAttribute(element, assertionId)) return SamlValidationResult.Fail(SamlFailure.DuplicateId);
        }

        var canonicalization = Children(signedInfo, DsigNamespace, "CanonicalizationMethod");
        var signatureMethod = Children(signedInfo, DsigNamespace, "SignatureMethod");
        var digestMethod = Children(reference, DsigNamespace, "DigestMethod");
        if (canonicalization.Count != 1 || canonicalization[0].GetAttribute("Algorithm") != ExclusiveC14N ||
            signatureMethod.Count != 1 || signatureMethod[0].GetAttribute("Algorithm") != RsaSha256 ||
            digestMethod.Count != 1 || digestMethod[0].GetAttribute("Algorithm") != Sha256)
            return SamlValidationResult.Fail(SamlFailure.AlgorithmNotAllowed);

        var transformsContainers = Children(reference, DsigNamespace, "Transforms");
        var transforms = transformsContainers.Count == 1 ? Children(transformsContainers[0], DsigNamespace, "Transform") : new List<XmlElement>();
        if (transforms.Count != 2 ||
            transforms[0].GetAttribute("Algorithm") != EnvelopedSignature ||
            transforms[1].GetAttribute("Algorithm") != ExclusiveC14N)
            return SamlValidationResult.Fail(SamlFailure.AlgorithmNotAllowed);

        try
        {
            var signedXml = new SamlSignedXml(assertion, assertionId);
            signedXml.LoadXml(signature);
            if (!signedXml.CheckSignature(expected.Certificate, true))
                return SamlValidationResult.Fail(SamlFailure.SignatureInvalid);
        }
        catch (CryptographicException)
        {
            return SamlValidationResult.Fail(SamlFailure.SignatureInvalid);
        }

        var assertionIssuers = Children(assertion, AssertionNamespace, "Issuer");
        if (assertionIssuers.Count != 1 || !string.Equals(assertionIssuers[0].InnerText.Trim(), expected.IdpEntityId, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.AssertionIssuerMismatch);

        var conditionElements = Children(assertion, AssertionNamespace, "Conditions");
        if (conditionElements.Count != 1) return SamlValidationResult.Fail(SamlFailure.ConditionsInvalid);
        var conditions = conditionElements[0];
        if (
            !DateTimeOffset.TryParse(conditions.GetAttribute("NotBefore"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var notBefore) ||
            !DateTimeOffset.TryParse(conditions.GetAttribute("NotOnOrAfter"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var notOnOrAfter))
            return SamlValidationResult.Fail(SamlFailure.ConditionsInvalid);

        var now = expected.Now.ToUniversalTime();
        if (notBefore > now + expected.ClockSkew) return SamlValidationResult.Fail(SamlFailure.NotBeforeInFuture);
        if (notOnOrAfter <= now - expected.ClockSkew) return SamlValidationResult.Fail(SamlFailure.NotOnOrAfterExpired);

        var restrictions = Children(conditions, AssertionNamespace, "AudienceRestriction");
        if (restrictions.Count == 0) return SamlValidationResult.Fail(SamlFailure.AudienceMismatch);
        foreach (var restriction in restrictions)
        {
            var audiences = Children(restriction, AssertionNamespace, "Audience").Select(audience => audience.InnerText.Trim());
            if (!audiences.Any(audience => string.Equals(audience, expected.SpEntityId, StringComparison.Ordinal)))
                return SamlValidationResult.Fail(SamlFailure.AudienceMismatch);
        }

        var subjects = Children(assertion, AssertionNamespace, "Subject");
        if (subjects.Count != 1) return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationMissing);
        var subject = subjects[0];

        var nameIds = Children(subject, AssertionNamespace, "NameID");
        if (nameIds.Count != 1) return SamlValidationResult.Fail(SamlFailure.NameIdInvalid);
        var nameId = nameIds[0];
        var subjectText = SingleText(nameId);
        var subjectId = subjectText?.Trim();
        if (subjectId is not { Length: >= 1 and <= 255 }) return SamlValidationResult.Fail(SamlFailure.NameIdInvalid);

        var confirmations = Children(subject, AssertionNamespace, "SubjectConfirmation");
        if (confirmations.Count == 0) return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationMissing);
        var bearer = confirmations.FirstOrDefault(confirmation => confirmation.GetAttribute("Method") == BearerConfirmation);
        if (bearer is null) return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationMethodInvalid);
        var confirmationDataElements = Children(bearer, AssertionNamespace, "SubjectConfirmationData");
        if (confirmationDataElements.Count != 1) return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationMissing);
        var confirmationData = confirmationDataElements[0];
        if (!string.Equals(confirmationData.GetAttribute("Recipient"), expected.AcsUrl, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.RecipientMismatch);
        if (!string.Equals(confirmationData.GetAttribute("InResponseTo"), expected.RequestId, StringComparison.Ordinal))
            return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationInResponseToMismatch);
        if (!DateTimeOffset.TryParse(confirmationData.GetAttribute("NotOnOrAfter"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var confirmationExpiry) ||
            confirmationExpiry <= now - expected.ClockSkew)
            return SamlValidationResult.Fail(SamlFailure.SubjectConfirmationExpired);

        var email = ResolveEmail(assertion, subjectId);
        if (email.Failure != SamlFailure.None) return SamlValidationResult.Fail(email.Failure);

        return new SamlValidationResult(SamlFailure.None,
            new SamlAssertion(assertionId, subjectId, email.Email!, ResolveName(assertion), notOnOrAfter));
    }

    static (SamlFailure Failure, string? Email) ResolveEmail(XmlElement assertion, string nameId)
    {
        var sawCandidate = false;
        foreach (var name in EmailAttributes)
        {
            var attributes = Attributes(assertion, name);
            if (attributes.Count == 0) continue;
            sawCandidate = true;
            if (attributes.Count != 1) continue;
            var value = SingleAttributeValue(attributes[0]);
            if (value is null) continue;
            var email = SessionService.NormalizeEmail(value);
            return IsEmail(email) ? (SamlFailure.None, email) : (SamlFailure.EmailInvalid, null);
        }

        var nameIdElement = Children(assertion, AssertionNamespace, "Subject")
            .SelectMany(subject => Children(subject, AssertionNamespace, "NameID"))
            .Single();
        if (nameIdElement.GetAttribute("Format") == EmailNameIdFormat)
        {
            var fallback = SessionService.NormalizeEmail(nameId);
            return IsEmail(fallback) ? (SamlFailure.None, fallback) : (SamlFailure.EmailInvalid, null);
        }

        return (sawCandidate ? SamlFailure.EmailAttributeInvalid : SamlFailure.EmailMissing, null);
    }

    static string? ResolveName(XmlElement assertion)
    {
        foreach (var name in new[] { "displayName", "name" })
        {
            var attributes = Attributes(assertion, name);
            if (attributes.Count != 1) continue;
            var value = SingleAttributeValue(attributes[0]);
            if (value is { Length: > 0 }) return value;
        }

        var given = SingleNamedValue(assertion, "givenName");
        var surname = SingleNamedValue(assertion, "sn");
        return string.Join(' ', new[] { given, surname }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } full
            ? full
            : null;
    }

    static string? SingleNamedValue(XmlElement assertion, string name)
    {
        var attributes = Attributes(assertion, name);
        return attributes.Count == 1 ? SingleAttributeValue(attributes[0]) : null;
    }

    static List<XmlElement> Attributes(XmlElement assertion, string name) =>
        Children(assertion, AssertionNamespace, "AttributeStatement")
            .SelectMany(statement => Children(statement, AssertionNamespace, "Attribute"))
            .Where(attribute => string.Equals(attribute.GetAttribute("Name"), name, StringComparison.Ordinal))
            .ToList();

    static string? SingleAttributeValue(XmlElement attribute)
    {
        var values = Children(attribute, AssertionNamespace, "AttributeValue");
        if (values.Count != 1) return null;
        var value = SingleText(values[0]);
        return value?.Trim() is { Length: > 0 } text ? text : null;
    }

    static bool IsEmail(string email) =>
        email.Length is >= 3 and <= 254 && email.IndexOf('@') > 0 && email.IndexOf('@') < email.Length - 1 && !email.Contains(' ', StringComparison.Ordinal);

    static string? SingleText(XmlElement element) =>
        element.ChildNodes.Count == 1 && element.ChildNodes[0] is XmlText text ? text.Value : null;

    static bool HasIdAttribute(XmlElement element, string id) =>
        element.GetAttribute("ID") == id || element.GetAttribute("Id") == id || element.GetAttribute("id") == id;

    static List<XmlElement> Children(XmlNode parent, string? namespaceUri, string localName)
    {
        var result = new List<XmlElement>();
        foreach (XmlNode node in parent.ChildNodes)
        {
            if (node is XmlElement element && element.LocalName == localName &&
                (namespaceUri is null || element.NamespaceURI == namespaceUri))
                result.Add(element);
        }
        return result;
    }

    static bool HasDoctype(byte[] xml) =>
        Encoding.UTF8.GetString(xml).Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
        Encoding.Unicode.GetString(xml).Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase);
}

internal sealed class SamlSignedXml : SignedXml
{
    readonly string _assertionId;
    readonly XmlElement _assertion;

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Only RSA-SHA256, SHA-256, enveloped, and exclusive C14N are supported; required implementations are registered at startup and rooted with DynamicDependency.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The validated payload is restricted to RSA-SHA256, SHA-256, enveloped, and exclusive C14N; XmlDsigXsltTransform is never selected.")]
    public SamlSignedXml(XmlElement assertion, string assertionId) : base(assertion)
    {
        _assertion = assertion;
        _assertionId = assertionId;
    }

    public override XmlElement? GetIdElement(XmlDocument? document, string idValue) =>
        string.Equals(idValue, _assertionId, StringComparison.Ordinal) ? _assertion : null;
}
