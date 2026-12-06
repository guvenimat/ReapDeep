using System.Text.Json;
using ReapDeep.QueryApi.Scim;

namespace ReapDeep.UnitTests;

public class ScimTests
{
    static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    static ScimRepository.ScimUserRow Row(string? memberRole = "viewer", string? externalId = null, bool scimTimestamps = false) =>
        new(42, "alice@scim.example.com", "Alice Example", new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), memberRole,
            new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc), externalId, "viewer",
            scimTimestamps ? new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc) : null,
            scimTimestamps ? new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc) : null);

    [Theory]
    [InlineData("userName eq \"Alice@SCIM.example.com\"", ScimFilterAttribute.UserName, "Alice@SCIM.example.com")]
    [InlineData("USERNAME EQ \"alice@scim.example.com\"", ScimFilterAttribute.UserName, "alice@scim.example.com")]
    [InlineData("externalId eq \"ext-1\"", ScimFilterAttribute.ExternalId, "ext-1")]
    [InlineData("externalid EQ \"ext-1\"", ScimFilterAttribute.ExternalId, "ext-1")]
    [InlineData("userName eq \"a\\\"b\"", ScimFilterAttribute.UserName, "a\"b")]
    [InlineData("userName eq \"a\\\\b\"", ScimFilterAttribute.UserName, "a\\b")]
    public void Valid_filters_parse(string input, ScimFilterAttribute attribute, string value)
    {
        Assert.True(ScimRules.TryParseFilter(input, out var filter));
        Assert.Equal(attribute, filter.Attribute);
        Assert.Equal(value, filter.Value);
    }

    [Theory]
    [InlineData("displayName eq \"x\"")]
    [InlineData("userName ne \"x\"")]
    [InlineData("userName eq x")]
    [InlineData("userName eq \"x")]
    [InlineData("userName eq \"x\" or id eq \"1\"")]
    [InlineData("")]
    public void Invalid_filters_are_rejected(string input) => Assert.False(ScimRules.TryParseFilter(input, out _));

    [Fact]
    public void Entra_style_patch_with_capitalised_operation_and_string_boolean_parses()
    {
        var body = Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"Replace","path":"active","value":"False"}]}
            """);
        Assert.True(ScimRules.TryParsePatch(body, out var plan, out var problem));
        Assert.Null(problem);
        Assert.True(plan.ActiveSet);
        Assert.False(plan.Active);
    }

    [Fact]
    public void Patch_value_object_updates_several_attributes()
    {
        var body = Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[
              {"op":"replace","value":{"active":false,"name.givenName":"Ada","displayName":"Ada Lovelace","externalId":"ext-2"}}]}
            """);
        Assert.True(ScimRules.TryParsePatch(body, out var plan, out _));
        Assert.True(plan.ActiveSet);
        Assert.False(plan.Active);
        Assert.Equal("Ada", plan.GivenName);
        Assert.Equal("Ada Lovelace", plan.DisplayName);
        Assert.Equal("ext-2", plan.ExternalId);
    }

    [Fact]
    public void Patch_supports_nested_name_and_email_paths()
    {
        Assert.True(ScimRules.TryParsePatch(Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"add","value":{"name":{"familyName":"Byron"}}}]}
            """), out var nested, out _));
        Assert.Equal("Byron", nested.FamilyName);
        Assert.True(ScimRules.TryParsePatch(Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"emails[type eq \"work\"].value","value":"New@SCIM.example.com"}]}
            """), out var email, out _));
        Assert.True(email.UserNameSet);
        Assert.Equal("New@SCIM.example.com", email.UserName);
    }

    [Fact]
    public void Patch_remove_of_a_required_attribute_is_no_target()
    {
        var body = Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"remove","path":"active"}]}
            """);
        Assert.False(ScimRules.TryParsePatch(body, out _, out var problem));
        Assert.Equal(ScimRules.NoTarget, problem!.ScimType);
        Assert.Equal(400, problem.Status);
    }

    [Fact]
    public void Patch_remove_of_external_id_clears_it()
    {
        var body = Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"remove","path":"externalId"}]}
            """);
        Assert.True(ScimRules.TryParsePatch(body, out var plan, out _));
        Assert.True(plan.ExternalIdSet);
        Assert.Null(plan.ExternalId);
    }

    [Fact]
    public void Patch_rejects_a_missing_patchop_schema()
    {
        var body = Json("""{"Operations":[{"op":"replace","path":"active","value":true}]}""");
        Assert.False(ScimRules.TryParsePatch(body, out _, out var problem));
        Assert.Equal("invalidSyntax", problem!.ScimType);
    }

    [Fact]
    public void Pagination_defaults_clamps_and_allows_zero()
    {
        Assert.Equal((0, 100), ScimRules.Page(null, null, 200));
        Assert.Equal((0, 0), ScimRules.Page(1, 0, 200));
        Assert.Equal((0, 100), ScimRules.Page(0, null, 200));
        Assert.Equal((0, 100), ScimRules.Page(-4, null, 200));
        Assert.Equal((2, 200), ScimRules.Page(3, 500, 200));
        Assert.Equal((1, 20), ScimRules.Page(2, 20, 200));
        Assert.Equal((0, 50), ScimRules.Page(null, null, 50));
        Assert.Equal((0, 50), ScimRules.Page(1, 500, 50));
    }

    [Theory]
    [InlineData("alice@scim.example.com", "Alice@SCIM.example.com", false)]
    [InlineData("alice@scim.example.com", "other@scim.example.com", true)]
    [InlineData("alice@scim.example.com", "not-an-email", true)]
    [InlineData("alice@scim.example.com", null, true)]
    public void User_name_mutability_compares_case_insensitively(string current, string? requested, bool differs) =>
        Assert.Equal(differs, ScimRules.UserNameDiffers(current, requested));

    [Fact]
    public void Patch_keeps_an_invalid_looking_user_name_for_the_mutability_check()
    {
        var body = Json("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"replace","path":"userName","value":"not-an-email"}]}
            """);
        Assert.True(ScimRules.TryParsePatch(body, out var plan, out _));
        Assert.True(plan.UserNameSet);
        Assert.Equal("not-an-email", plan.UserName);
        Assert.True(ScimRules.UserNameDiffers("alice@scim.example.com", plan.UserName));
    }

    [Fact]
    public void Partition_keys_use_the_token_or_the_client_ip()
    {
        var token = new ScimRepository.ScimTokenRecord(7, 3);
        Assert.Equal("scim:token:7", ScimRules.PartitionKey(token, "10.0.0.1"));
        Assert.Equal("scim:ip:10.0.0.1", ScimRules.PartitionKey(null, "10.0.0.1"));
        Assert.Equal("scim:ip:unknown", ScimRules.PartitionKey(null, null));
    }

    [Fact]
    public void Unique_violations_are_classified_by_constraint()
    {
        Assert.True(ScimRules.IsEmailConflict("23505", "users_email_key"));
        Assert.False(ScimRules.IsEmailConflict("23505", "scim_users_organization_external"));
        Assert.False(ScimRules.IsEmailConflict("23503", "users_email_key"));
        Assert.True(ScimRules.IsExternalIdConflict("23505", "scim_users_organization_external"));
        Assert.False(ScimRules.IsExternalIdConflict("23505", "users_email_key"));
    }

    [Fact]
    public void Mapping_uses_the_membership_when_no_scim_row_exists()
    {
        var resource = ScimMapper.ToResource(Row(), "https://app.example.com/scim/v2");
        Assert.Equal(("42", "alice@scim.example.com", true), (resource.Id, resource.UserName, resource.Active));
        Assert.Equal("https://app.example.com/scim/v2/Users/42", resource.Meta.Location);
        Assert.Equal("User", resource.Meta.ResourceType);
        Assert.Equal(new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc), resource.Meta.Created);
        Assert.Equal(new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc), resource.Meta.LastModified);
        Assert.Equal("Alice Example", resource.Name.Formatted);
        Assert.Equal("Alice Example", resource.DisplayName);
        Assert.Equal("work", resource.Emails[0].Type);
    }

    [Fact]
    public void Mapping_an_inactive_scim_user_uses_the_scim_timestamps()
    {
        var resource = ScimMapper.ToResource(Row(memberRole: null, externalId: "ext-9", scimTimestamps: true), "https://app.example.com/scim/v2");
        Assert.False(resource.Active);
        Assert.Equal("ext-9", resource.ExternalId);
        Assert.Equal(new DateTime(2025, 2, 1, 0, 0, 0, DateTimeKind.Utc), resource.Meta.Created);
        Assert.Equal(new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc), resource.Meta.LastModified);
    }

    [Fact]
    public void User_input_normalizes_email_and_composes_the_display_name()
    {
        Assert.True(ScimRules.TryParseCreate(Json("""
            {"userName":"New@SCIM.example.com","externalId":"ext-3","name":{"givenName":"Ada","familyName":"Lovelace"}}
            """), out var input, out var active, out var problem));
        Assert.Null(problem);
        Assert.True(active);
        Assert.Equal("new@scim.example.com", input.UserName);
        Assert.Equal("Ada Lovelace", input.DisplayName);
        Assert.Equal("ext-3", input.ExternalId);
    }

    [Fact]
    public void User_input_falls_back_to_display_name_then_the_local_part()
    {
        Assert.True(ScimRules.TryParseCreate(Json("""{"userName":"ada@scim.example.com","displayName":"Ada"}"""), out var named, out _, out _));
        Assert.Equal("Ada", named.DisplayName);
        Assert.True(ScimRules.TryParseCreate(Json("""{"userName":"ada@scim.example.com"}"""), out var local, out _, out _));
        Assert.Equal("ada", local.DisplayName);
    }

    [Fact]
    public void User_input_rejects_an_invalid_email_and_an_unknown_boolean()
    {
        Assert.False(ScimRules.TryParseCreate(Json("""{"userName":"not-an-email"}"""), out _, out _, out var invalid));
        Assert.Equal("invalidValue", invalid!.ScimType);
        Assert.False(ScimRules.TryParseCreate(Json("""{"userName":"ada@scim.example.com","active":"yes"}"""), out _, out _, out var boolean));
        Assert.Equal("invalidValue", boolean!.ScimType);
    }

    [Fact]
    public void Tokens_are_prefixed_random_hex_and_hashed_with_sha256()
    {
        var first = ScimRules.NewToken();
        var second = ScimRules.NewToken();
        Assert.StartsWith("scim_", first);
        Assert.Equal(69, first.Length);
        Assert.Matches("^[0-9a-f]{64}$", first[5..]);
        Assert.NotEqual(first, second);
        Assert.Matches("^[0-9a-f]{64}$", ScimRules.Hash(first));
        Assert.Equal(ScimRules.Hash(first), ScimRules.Hash(first));
        Assert.NotEqual(ScimRules.Hash(first), ScimRules.Hash(second));
    }

    [Theory]
    [InlineData("owner", true)]
    [InlineData("admin", true)]
    [InlineData("editor", false)]
    [InlineData("viewer", false)]
    [InlineData(null, false)]
    public void Owners_and_admins_are_protected(string? role, bool expected) => Assert.Equal(expected, ScimRules.IsProtected(role));

    [Fact]
    public void Error_bodies_use_the_scim_schema_and_a_string_status()
    {
        var body = ScimErrorBody.Create(409, ScimErrors.Uniqueness, ScimRules.Uniqueness);
        var json = JsonSerializer.Serialize(body, ScimJsonContext.Default.ScimErrorBody);
        Assert.Contains("\"schemas\":[\"urn:ietf:params:scim:api:messages:2.0:Error\"]", json);
        Assert.Contains("\"status\":\"409\"", json);
        Assert.Contains("\"scimType\":\"uniqueness\"", json);
        Assert.Contains("\"detail\":", json);
    }

    [Fact]
    public void Protocol_json_uses_camel_case_and_capitalised_resources()
    {
        var resource = ScimMapper.ToResource(Row(), "https://app.example.com/scim/v2");
        var userJson = JsonSerializer.Serialize(resource, ScimJsonContext.Default.ScimUserResource);
        Assert.Contains("\"userName\":\"alice@scim.example.com\"", userJson);
        Assert.DoesNotContain("\"user_name\"", userJson);
        Assert.Contains("\"displayName\":", userJson);
        var listJson = JsonSerializer.Serialize(ScimUsersResponse.Create(1, 1, 1, [resource]), ScimJsonContext.Default.ScimUsersResponse);
        Assert.Contains("\"totalResults\":1", listJson);
        Assert.Contains("\"Resources\":[", listJson);
        Assert.Contains("\"urn:ietf:params:scim:api:messages:2.0:ListResponse\"", listJson);
    }

    [Fact]
    public void Discovery_documents_advertise_the_spec_capabilities()
    {
        var config = ScimServiceProviderConfig.Create(200);
        Assert.True(config.Patch.Supported);
        Assert.False(config.Bulk.Supported);
        Assert.True(config.Filter.Supported);
        Assert.Equal(200, config.Filter.MaxResults);
        Assert.False(config.ChangePassword.Supported);
        Assert.False(config.Sort.Supported);
        Assert.False(config.Etag.Supported);
        Assert.Equal("oauthbearertoken", config.AuthenticationSchemes[0].Type);
        var types = ScimResourceTypesResponse.Create();
        Assert.Equal("User", types.Resources[0].Id);
        var schemas = ScimSchemasResponse.Create();
        Assert.Contains(schemas.Resources[0].Attributes, attribute => attribute.Name == "userName" && attribute.Required);
        Assert.Contains(schemas.Resources[0].Attributes, attribute => attribute.Name == "active");
    }
}
