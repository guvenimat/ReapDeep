using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;
using ReapDeep.Analytics;
using ReapDeep.QueryApi.Sso;

namespace ReapDeep.UnitTests;

public class SamlTests
{
    const string Idp = "https://idp.example.com/saml";
    const string Sp = "http://localhost:3000/api/v1/auth/sso/saml/metadata";
    const string Acs = "http://localhost:3000/api/v1/auth/sso/saml/acs";
    const string RequestId = "_0123456789abcdef0123456789abcdef";
    const string Dave = "saml.dave@saml.example.com";
    const string Timeline = "yyyy-MM-ddTHH:mm:ssZ";

    static readonly Lazy<(RSA Rsa, X509Certificate2 Certificate)> IdpKey = new(() => CreateKey("CN=saml-idp.example"));
    static readonly Lazy<(RSA Rsa, X509Certificate2 Certificate)> AttackerKey = new(() => CreateKey("CN=attacker.example"));

    [Fact]
    public void A_valid_signed_assertion_passes()
    {
        var result = Validate(Sign(new ResponseOptions()));
        Assert.Equal(SamlFailure.None, result.Failure);
        Assert.Equal((Dave, Dave), (result.Assertion!.Subject, result.Assertion.Email));
        Assert.Equal("Dave Saml", result.Assertion.Name);
    }

    [Fact]
    public void A_tampered_name_id_fails_the_signature()
    {
        var signed = Sign(new ResponseOptions()).Replace(">saml.dave@saml.example.com</saml:NameID>",
            ">attacker@example.org</saml:NameID>", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.SignatureInvalid, Validate(signed).Failure);
    }

    [Fact]
    public void A_signature_from_another_key_is_rejected_even_with_an_attacker_certificate_in_key_info()
    {
        var signed = Sign(new ResponseOptions(), AttackerKey.Value.Rsa, AttackerKey.Value.Certificate);
        Assert.Equal(SamlFailure.SignatureInvalid, Validate(signed).Failure);
    }

    [Fact]
    public void A_second_assertion_is_rejected()
    {
        var signed = Sign(new ResponseOptions());
        var evil = Assertion(ResponseOptions.EvilAssertion);
        var wrapped = signed.Replace("</samlp:Response>", evil + "</samlp:Response>", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.AssertionCountInvalid, Validate(wrapped).Failure);
    }

    [Fact]
    public void A_signed_assertion_moved_into_extensions_is_rejected()
    {
        var document = Load(Sign(new ResponseOptions()));
        var root = document.DocumentElement!;
        var assertion = (XmlElement)document.GetElementsByTagName("Assertion", SamlResponseValidator.AssertionNamespace)[0]!;
        var extensions = document.CreateElement("samlp", "Extensions", SamlResponseValidator.ProtocolNamespace);
        root.InsertBefore(extensions, root.FirstChild);
        root.RemoveChild(assertion);
        extensions.AppendChild(assertion);
        root.AppendChild(document.ImportNode(Load(Assertion(ResponseOptions.EvilAssertion)).DocumentElement!, true));
        Assert.Equal(SamlFailure.AssertionCountInvalid, Validate(document.OuterXml).Failure);
    }

    [Fact]
    public void A_duplicate_id_is_rejected()
    {
        var signed = Sign(new ResponseOptions());
        var duplicate = "<samlp:Extensions><x:Evil xmlns:x=\"urn:test\" ID=\"_a1\"/></samlp:Extensions>";
        Assert.Equal(SamlFailure.DuplicateId, Validate(signed.Replace("</samlp:Response>", duplicate + "</samlp:Response>", StringComparison.Ordinal)).Failure);
    }

    [Fact]
    public void With_comments_canonicalization_is_rejected()
    {
        var signed = Sign(new ResponseOptions())
            .Replace(SamlResponseValidator.ExclusiveC14N + "\"", SamlResponseValidator.ExclusiveC14N + "WithComments\"", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.AlgorithmNotAllowed, Validate(signed).Failure);
    }

    [Fact]
    public void A_sha1_signature_algorithm_is_rejected()
    {
        var signed = Sign(new ResponseOptions())
            .Replace(SamlResponseValidator.RsaSha256, "http://www.w3.org/2000/09/xmldsig#rsa-sha1", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.AlgorithmNotAllowed, Validate(signed).Failure);
    }

    [Fact]
    public void A_sha1_digest_algorithm_is_rejected()
    {
        var signed = Sign(new ResponseOptions())
            .Replace(SamlResponseValidator.Sha256, "http://www.w3.org/2000/09/xmldsig#sha1", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.AlgorithmNotAllowed, Validate(signed).Failure);
    }

    [Fact]
    public void An_extra_transform_is_rejected()
    {
        var signed = Sign(new ResponseOptions()).Replace("</Transforms>",
            "<Transform Algorithm=\"http://www.w3.org/TR/1999/REC-xslt-19991116\"/></Transforms>", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.AlgorithmNotAllowed, Validate(signed).Failure);
    }

    [Fact]
    public void A_dtd_is_rejected()
    {
        var signed = "<!DOCTYPE samlp:Response [<!ENTITY x \"y\">]>" + Sign(new ResponseOptions());
        Assert.Equal(SamlFailure.DtdRejected, Validate(signed).Failure);
    }

    [Fact]
    public void An_encrypted_assertion_is_rejected()
    {
        var signed = Sign(new ResponseOptions())
            .Replace("<saml:Assertion ", "<saml:EncryptedAssertion ", StringComparison.Ordinal)
            .Replace("</saml:Assertion>", "</saml:EncryptedAssertion>", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.EncryptedAssertion, Validate(signed).Failure);
    }

    [Theory]
    [InlineData("destination", SamlFailure.DestinationMismatch)]
    [InlineData("response-in-response-to", SamlFailure.ResponseInResponseToMismatch)]
    [InlineData("status", SamlFailure.StatusNotSuccess)]
    [InlineData("response-issuer", SamlFailure.ResponseIssuerMismatch)]
    [InlineData("recipient", SamlFailure.RecipientMismatch)]
    [InlineData("confirmation-in-response-to", SamlFailure.SubjectConfirmationInResponseToMismatch)]
    [InlineData("audience", SamlFailure.AudienceMismatch)]
    [InlineData("conditions-expiry", SamlFailure.NotOnOrAfterExpired)]
    [InlineData("conditions-not-before", SamlFailure.NotBeforeInFuture)]
    [InlineData("confirmation-expiry", SamlFailure.SubjectConfirmationExpired)]
    [InlineData("assertion-issuer", SamlFailure.AssertionIssuerMismatch)]
    [InlineData("name-id-comments", SamlFailure.NameIdInvalid)]
    [InlineData("email-missing", SamlFailure.EmailMissing)]
    [InlineData("email-two-values", SamlFailure.EmailAttributeInvalid)]
    public void Each_rule_has_a_distinct_failure(string mutation, SamlFailure expected)
    {
        var options = new ResponseOptions();
        switch (mutation)
        {
            case "destination": options.Destination = Acs + "/other"; break;
            case "response-in-response-to": options.ResponseInResponseTo = "_other"; break;
            case "status": options.Status = "urn:oasis:names:tc:SAML:2.0:status:Requester"; break;
            case "response-issuer": options.ResponseIssuer = "https://evil.example.com"; break;
            case "recipient": options.Recipient = Acs + "/other"; break;
            case "confirmation-in-response-to": options.ConfirmationInResponseTo = "_other"; break;
            case "audience": options.Audience = Sp + "/other"; break;
            case "conditions-expiry": options.ConditionsNotOnOrAfter = options.Now.AddMinutes(-10); break;
            case "conditions-not-before": options.ConditionsNotBefore = options.Now.AddMinutes(10); break;
            case "confirmation-expiry": options.ConfirmationNotOnOrAfter = options.Now.AddMinutes(-10); break;
            case "assertion-issuer": options.AssertionIssuer = "https://evil.example.com"; break;
            case "name-id-comments": options.NameIdComments = true; break;
            case "email-missing":
                options.IncludeEmailAttribute = false;
                options.NameIdFormat = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent";
                break;
            case "email-two-values":
                options.EmailValues = 2;
                options.NameIdFormat = "urn:oasis:names:tc:SAML:2.0:nameid-format:persistent";
                break;
        }
        Assert.Equal(expected, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void The_name_id_can_supply_the_email_when_its_format_is_email_address()
    {
        var options = new ResponseOptions { IncludeEmailAttribute = false };
        var result = Validate(Sign(options));
        Assert.Equal(SamlFailure.None, result.Failure);
        Assert.Equal(Dave, result.Assertion!.Email);
    }

    [Fact]
    public void An_unsigned_assertion_is_rejected()
    {
        Assert.Equal(SamlFailure.SignatureMissing, Validate(Response(new ResponseOptions())).Failure);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#_other")]
    public void A_reference_that_does_not_point_to_the_assertion_is_rejected(string uri)
    {
        var signed = Sign(new ResponseOptions()).Replace("URI=\"#_a1\"", $"URI=\"{uri}\"", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.SignatureReferenceInvalid, Validate(signed).Failure);
    }

    [Fact]
    public void A_wrong_root_element_is_rejected()
    {
        var signed = Sign(new ResponseOptions())
            .Replace("<samlp:Response ", "<samlp:ResponseX ", StringComparison.Ordinal)
            .Replace("</samlp:Response>", "</samlp:ResponseX>", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.RootNotResponse, Validate(signed).Failure);
    }

    [Fact]
    public void A_wrong_response_version_is_rejected()
    {
        var signed = Sign(new ResponseOptions()).Replace("ID=\"_r1\" Version=\"2.0\"", "ID=\"_r1\" Version=\"1.1\"", StringComparison.Ordinal);
        Assert.Equal(SamlFailure.WrongVersion, Validate(signed).Failure);
    }

    [Fact]
    public void A_missing_destination_is_rejected()
    {
        Assert.Equal(SamlFailure.DestinationMissing, Validate(Sign(new ResponseOptions { Destination = "" })).Failure);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Missing_condition_bounds_are_rejected(bool notBefore, bool notOnOrAfter)
    {
        var options = new ResponseOptions { IncludeConditionsNotBefore = notBefore, IncludeConditionsNotOnOrAfter = notOnOrAfter };
        Assert.Equal(SamlFailure.ConditionsInvalid, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void A_non_bearer_confirmation_is_rejected()
    {
        var options = new ResponseOptions { ConfirmationMethod = "urn:oasis:names:tc:SAML:2.0:cm:holder-of-key" };
        Assert.Equal(SamlFailure.SubjectConfirmationMethodInvalid, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void Malformed_xml_is_rejected()
    {
        Assert.Equal(SamlFailure.MalformedXml, Validate("<samlp:Response").Failure);
    }

    [Fact]
    public void An_invalid_email_value_is_rejected()
    {
        var options = new ResponseOptions { EmailValue = "not-an-email" };
        Assert.Equal(SamlFailure.EmailInvalid, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void Every_audience_restriction_must_match()
    {
        var options = new ResponseOptions { SecondAudience = "https://evil.example.com" };
        Assert.Equal(SamlFailure.AudienceMismatch, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void Missing_audience_restrictions_are_rejected()
    {
        var options = new ResponseOptions { IncludeAudienceRestriction = false };
        Assert.Equal(SamlFailure.AudienceMismatch, Validate(Sign(options)).Failure);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Name_id_extra_node_types_are_rejected(bool cdata, bool processingInstruction)
    {
        var options = new ResponseOptions { NameIdCData = cdata, NameIdProcessingInstruction = processingInstruction };
        Assert.Equal(SamlFailure.NameIdInvalid, Validate(Sign(options)).Failure);
    }

    [Fact]
    public void An_assertion_nested_under_advice_is_rejected()
    {
        var document = Load(Sign(new ResponseOptions()));
        var root = document.DocumentElement!;
        var assertion = (XmlElement)document.GetElementsByTagName("Assertion", SamlResponseValidator.AssertionNamespace)[0]!;
        var advice = document.CreateElement("saml", "Advice", SamlResponseValidator.AssertionNamespace);
        root.RemoveChild(assertion);
        root.AppendChild(advice);
        advice.AppendChild(assertion);
        Assert.Equal(SamlFailure.AssertionCountInvalid, Validate(document.OuterXml).Failure);
    }

    [Fact]
    public void An_empty_email_attribute_is_skipped_for_a_valid_mail_attribute()
    {
        var options = new ResponseOptions { EmailValues = 0, MailValue = Dave };
        var result = Validate(Sign(options));
        Assert.Equal(SamlFailure.None, result.Failure);
        Assert.Equal(Dave, result.Assertion!.Email);
    }

    [Fact]
    public void A_certificate_can_be_pem_or_der_and_is_normalized()
    {
        var der = Convert.ToBase64String(IdpKey.Value.Certificate.RawData);
        var normalized = SamlRules.NormalizeCertificate("-----BEGIN CERTIFICATE-----\n" + der + "\n-----END CERTIFICATE-----");
        Assert.Equal(der, normalized);
        Assert.Equal(der, SamlRules.NormalizeCertificate(der));
    }

    [Fact]
    public void Invalid_expired_and_small_certificates_are_rejected()
    {
        Assert.Equal("sso.invalid_certificate", Code(() => SamlRules.NormalizeCertificate("not a certificate")));

        using var smallRsa = RSA.Create(1024);
        using var small = new CertificateRequest("CN=small", smallRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal("sso.weak_certificate_key", Code(() => SamlRules.NormalizeCertificate(Convert.ToBase64String(small.RawData))));

        using var expiredRsa = RSA.Create(2048);
        using var expired = new CertificateRequest("CN=expired", expiredRsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
        Assert.Equal("sso.expired_certificate", Code(() => SamlRules.NormalizeCertificate(Convert.ToBase64String(expired.RawData))));

        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var ecCertificate = new CertificateRequest("CN=ec", ec, HashAlgorithmName.SHA256).CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal("sso.weak_certificate_key", Code(() => SamlRules.NormalizeCertificate(Convert.ToBase64String(ecCertificate.RawData))));
    }

    [Fact]
    public void Entity_ids_and_sso_urls_are_validated()
    {
        Assert.Equal("https://idp.example.com/saml", SamlRules.NormalizeEntityId(" https://idp.example.com/saml "));
        Assert.Equal("sso.invalid_idp_entity_id", Code(() => SamlRules.NormalizeEntityId(new string('x', 1025))));
        Assert.Equal("https://idp.example.com/sso", SamlRules.NormalizeSsoUrl("https://idp.example.com/sso", false));
        Assert.Equal("sso.invalid_idp_sso_url", Code(() => SamlRules.NormalizeSsoUrl("http://idp.example.com/sso", false)));
        Assert.Equal("sso.invalid_idp_sso_url", Code(() => SamlRules.NormalizeSsoUrl("https://idp.example.com/sso#fragment", true)));
        Assert.Equal("sso.invalid_idp_sso_url", Code(() => SamlRules.NormalizeSsoUrl("/relative", true)));
    }

    [Fact]
    public void An_authn_request_round_trips_through_deflate_and_base64()
    {
        var xml = SamlRequest.BuildAuthnRequest(Sp, Acs, "https://idp.example.com/sso", RequestId, DateTimeOffset.UtcNow);
        var document = Load(SamlRequest.Decode(SamlRequest.Encode(xml)));
        var root = document.DocumentElement!;
        Assert.Equal(("AuthnRequest", SamlResponseValidator.ProtocolNamespace), (root.LocalName, root.NamespaceURI));
        Assert.Equal(("2.0", RequestId, Acs, "https://idp.example.com/sso"),
            (root.GetAttribute("Version"), root.GetAttribute("ID"), root.GetAttribute("AssertionConsumerServiceURL"), root.GetAttribute("Destination")));
        Assert.Equal(SamlRequest.HttpPostBinding, root.GetAttribute("ProtocolBinding"));
        Assert.Equal(Sp, root.GetElementsByTagName("Issuer", SamlResponseValidator.AssertionNamespace)[0]!.InnerText);
        var policy = (XmlElement)root.GetElementsByTagName("NameIDPolicy", SamlResponseValidator.ProtocolNamespace)[0]!;
        Assert.Equal(SamlResponseValidator.EmailNameIdFormat, policy.GetAttribute("Format"));
        Assert.Equal("true", policy.GetAttribute("AllowCreate"));
    }

    [Fact]
    public void The_sp_metadata_contains_the_entity_id_and_acs()
    {
        var document = Load(SamlMetadata.Build(Sp, Acs));
        var root = document.DocumentElement!;
        Assert.Equal(("EntityDescriptor", "urn:oasis:names:tc:SAML:2.0:metadata"), (root.LocalName, root.NamespaceURI));
        Assert.Equal(Sp, root.GetAttribute("entityID"));
        var descriptor = (XmlElement)root.GetElementsByTagName("SPSSODescriptor", root.NamespaceURI)[0]!;
        Assert.Equal(("false", "true"), (descriptor.GetAttribute("AuthnRequestsSigned"), descriptor.GetAttribute("WantAssertionsSigned")));
        var acs = (XmlElement)root.GetElementsByTagName("AssertionConsumerService", root.NamespaceURI)[0]!;
        Assert.Equal((Acs, SamlRequest.HttpPostBinding), (acs.GetAttribute("Location"), acs.GetAttribute("Binding")));
        Assert.Equal(SamlResponseValidator.EmailNameIdFormat,
            root.GetElementsByTagName("NameIDFormat", root.NamespaceURI)[0]!.InnerText);
    }

    static string Code(Action action) => Assert.Throws<ValidationException>(action).Error.Code;

    static SamlValidationResult Validate(string xml) => SamlResponseValidator.Validate(Encoding.UTF8.GetBytes(xml), new SamlValidationExpectations(
        Idp, Sp, Acs, RequestId, IdpKey.Value.Certificate, DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2)));

    static (RSA, X509Certificate2) CreateKey(string subject)
    {
        var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return (rsa, certificate);
    }

    static string Sign(ResponseOptions options, RSA? signingKey = null, X509Certificate2? keyInfoCertificate = null)
    {
        var document = Load(Response(options));
        var assertion = (XmlElement)document.GetElementsByTagName("Assertion", SamlResponseValidator.AssertionNamespace)[0]!;
        var signedXml = new SignedXml(assertion) { SigningKey = signingKey ?? IdpKey.Value.Rsa };
        signedXml.SignedInfo!.CanonicalizationMethod = SamlResponseValidator.ExclusiveC14N;
        signedXml.SignedInfo.SignatureMethod = SamlResponseValidator.RsaSha256;
        var reference = new Reference("#" + assertion.GetAttribute("ID")) { DigestMethod = SamlResponseValidator.Sha256 };
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(keyInfoCertificate ?? IdpKey.Value.Certificate));
        signedXml.KeyInfo = keyInfo;
        signedXml.ComputeSignature();
        assertion.AppendChild(document.ImportNode(signedXml.GetXml(), true));
        return document.OuterXml;
    }

    static string Response(ResponseOptions options)
    {
        var nameId = options.NameIdComments ? Dave + "<!---->.example.com" : Dave;
        if (options.NameIdCData) nameId = Dave + "<![CDATA[evil]]>";
        if (options.NameIdProcessingInstruction) nameId = Dave + "<?evil x?>";
        var emailValue = options.EmailValue ?? Dave;
        var emailValues = options.EmailValues switch
        {
            0 => "<saml:AttributeValue></saml:AttributeValue>",
            1 => $"<saml:AttributeValue>{emailValue}</saml:AttributeValue>",
            _ => $"<saml:AttributeValue>{emailValue}</saml:AttributeValue><saml:AttributeValue>other@example.com</saml:AttributeValue>",
        };
        var emailAttribute = options.IncludeEmailAttribute ? $"<saml:Attribute Name=\"email\">{emailValues}</saml:Attribute>" : "";
        var mailAttribute = options.MailValue is null
            ? ""
            : $"<saml:Attribute Name=\"mail\"><saml:AttributeValue>{options.MailValue}</saml:AttributeValue></saml:Attribute>";
        var nameAttribute = options.DisplayName is null
            ? ""
            : $"<saml:Attribute Name=\"displayName\"><saml:AttributeValue>{options.DisplayName}</saml:AttributeValue></saml:Attribute>";
        var responseIssuer = options.ResponseIssuer is null ? "" : $"<saml:Issuer>{options.ResponseIssuer}</saml:Issuer>";
        var notBefore = options.IncludeConditionsNotBefore ? $" NotBefore=\"{Stamp(options.ConditionsNotBefore)}\"" : "";
        var notOnOrAfter = options.IncludeConditionsNotOnOrAfter ? $" NotOnOrAfter=\"{Stamp(options.ConditionsNotOnOrAfter)}\"" : "";
        var restriction = options.IncludeAudienceRestriction
            ? $"<saml:AudienceRestriction><saml:Audience>{options.Audience}</saml:Audience></saml:AudienceRestriction>"
            : "";
        var secondRestriction = options.SecondAudience is null
            ? ""
            : $"<saml:AudienceRestriction><saml:Audience>{options.SecondAudience}</saml:Audience></saml:AudienceRestriction>";
        return $"""
<samlp:Response xmlns:samlp="urn:oasis:names:tc:SAML:2.0:protocol" xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_r1" Version="2.0" IssueInstant="{Stamp(options.Now)}" Destination="{options.Destination}" InResponseTo="{options.ResponseInResponseTo}">
  {responseIssuer}
  <samlp:Status><samlp:StatusCode Value="{options.Status}"/></samlp:Status>
  <saml:Assertion ID="_a1" Version="2.0" IssueInstant="{Stamp(options.Now)}">
    <saml:Issuer>{options.AssertionIssuer}</saml:Issuer>
    <saml:Subject>
      <saml:NameID Format="{options.NameIdFormat}">{nameId}</saml:NameID>
      <saml:SubjectConfirmation Method="{options.ConfirmationMethod}">
        <saml:SubjectConfirmationData Recipient="{options.Recipient}" InResponseTo="{options.ConfirmationInResponseTo}" NotOnOrAfter="{Stamp(options.ConfirmationNotOnOrAfter)}"/>
      </saml:SubjectConfirmation>
    </saml:Subject>
    <saml:Conditions{notBefore}{notOnOrAfter}>
      {restriction}{secondRestriction}
    </saml:Conditions>
    <saml:AttributeStatement>{emailAttribute}{mailAttribute}{nameAttribute}</saml:AttributeStatement>
  </saml:Assertion>
</samlp:Response>
""";
    }

    static string Stamp(DateTimeOffset value) => value.UtcDateTime.ToString(Timeline, CultureInfo.InvariantCulture);

    static XmlDocument Load(string xml)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        document.Load(reader);
        return document;
    }

    sealed class ResponseOptions
    {
        public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;
        public string Destination { get; set; } = Acs;
        public string ResponseInResponseTo { get; set; } = RequestId;
        public string Status { get; set; } = SamlResponseValidator.SuccessStatus;
        public string? ResponseIssuer { get; set; } = Idp;
        public string AssertionIssuer { get; set; } = Idp;
        public string NameIdFormat { get; set; } = SamlResponseValidator.EmailNameIdFormat;
        public bool NameIdComments { get; set; }
        public bool NameIdCData { get; set; }
        public bool NameIdProcessingInstruction { get; set; }
        public string Recipient { get; set; } = Acs;
        public string ConfirmationMethod { get; set; } = SamlResponseValidator.BearerConfirmation;
        public string ConfirmationInResponseTo { get; set; } = RequestId;
        public DateTimeOffset ConfirmationNotOnOrAfter { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);
        public bool IncludeConditionsNotBefore { get; set; } = true;
        public bool IncludeConditionsNotOnOrAfter { get; set; } = true;
        public DateTimeOffset ConditionsNotBefore { get; set; } = DateTimeOffset.UtcNow.AddMinutes(-5);
        public DateTimeOffset ConditionsNotOnOrAfter { get; set; } = DateTimeOffset.UtcNow.AddMinutes(5);
        public string Audience { get; set; } = Sp;
        public string? SecondAudience { get; set; }
        public bool IncludeAudienceRestriction { get; set; } = true;
        public bool IncludeEmailAttribute { get; set; } = true;
        public int EmailValues { get; set; } = 1;
        public string? EmailValue { get; set; }
        public string? MailValue { get; set; }
        public string? DisplayName { get; set; } = "Dave Saml";

        public static string EvilAssertion => """
<saml:Assertion xmlns:saml="urn:oasis:names:tc:SAML:2.0:assertion" ID="_evil" Version="2.0" IssueInstant="2026-12-06T00:00:00Z">
  <saml:Issuer>https://evil.example.com</saml:Issuer>
  <saml:Subject><saml:NameID Format="urn:oasis:names:tc:SAML:1.1:nameid-format:emailAddress">attacker@example.org</saml:NameID></saml:Subject>
</saml:Assertion>
""";
    }

    static string Assertion(string xml) => xml;
}
