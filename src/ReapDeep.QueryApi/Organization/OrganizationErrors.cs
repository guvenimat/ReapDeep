using ReapDeep.Analytics;

namespace ReapDeep.QueryApi.Organization;

public static class OrganizationErrors
{
    public static readonly ApiError ApiKeyNotFound = new("api_key.not_found", "API key not found");

    public static readonly ApiError ValidEmailRequired = new("organization.valid_email_required", "A valid email is required");

    public static readonly ApiError ProjectSettingsRequired = new("organization.project_settings_required", "anonymize_ip or sensitive_data_scan is required");

    public static readonly ApiError OnlyOwnersAddOwners = new("organization.only_owners_add_owners", "Only owners can add owners");

    public static readonly ApiError UserAlreadyMember = new("organization.user_already_member", "This user is already a member");

    public static readonly ApiError MemberNotFound = new("member.not_found", "Member not found");

    public static readonly ApiError InvalidProjectAccess = new("organization.invalid_project_access", "Project access must list projects from this organization");

    public static readonly ApiError MemberAlreadySetPassword = new("organization.member_already_set_password", "This member has already set a password");

    public static readonly ApiError ChangeOwnPasswordAccountInstead = new("organization.change_own_password_account_instead", "Change your own password in Account instead");

    public static readonly ApiError OnlyOwnersLinkOwners = new("organization.only_owners_link_owners", "Only owners can create links for owners");

    public static readonly ApiError ActionRequiresOwnerAdminRole = new("organization.action_requires_owner_admin_role", "This action requires the owner or admin role");

    public static readonly ApiError OnlyOwnersChangeOwners = new("organization.only_owners_change_owners", "Only owners can change owners");

    public static readonly ApiError OrganizationNeedsLeastOwner = new("organization.organization_needs_least_owner", "An organization needs at least one owner");

    public static ApiError MemberAddedButInvitationEmailFailed(object? error) =>
        new("organization.member_added_but_invitation_email_failed", $"The member was added but the invitation email failed ({error}); use the invite link instead");

    public static readonly ApiError SmtpServerConfiguredInvitations = new("organization.smtp_server_configured_invitations", "No SMTP server is configured for invitations");

    public static ApiError InvitationEmailFailed(object? error) =>
        new("organization.invitation_email_failed", $"The invitation email failed ({error})");

    public static readonly ApiError TooManyLinksMemberLastHour = new("organization.too_many_links_member_last_hour", "Too many links for this member in the last hour; try again later");

    public static readonly ApiError AnonymizeIpRequired = new("organization.anonymize_ip_required", "anonymize_ip is required");

    public static readonly ApiError AutocaptureEnabledRequired = new("organization.autocapture_enabled_required", "enabled is required");

    public static readonly ApiError ReplayEnabledRequired = new("organization.replay_enabled_required", "enabled is required");

    public static readonly ApiError ReplaySampleRateRequired = new("organization.replay_sample_rate_required", "sample_rate is required");

    public static readonly ApiError ReplaySampleRateOutOfRange = new("organization.replay_sample_rate_out_of_range", "sample_rate must be between 0 and 100", "sample_rate");

    public static readonly ApiError ConfirmMustProjectName = new("organization.confirm_must_project_name", "confirm must be the project's name");

    public static readonly ApiError InvalidRetentionDays = new("project.invalid_retention_days", $"retention_days must be one of {string.Join(", ", DataRetention.AllowedDays)}");

    public static readonly ApiError InvalidDataRegion = new("project.invalid_data_region", $"data_region must be one of {string.Join(", ", DataRegions.All)}", "data_region");

    public static readonly ApiError RetentionConfirmationRequired = new("project.retention_confirmation_required", "confirm must be the project's name to shorten data retention");

    public static ApiError UnknownTimezone(object? timezone) =>
        new("organization.unknown_timezone", $"Unknown timezone: {timezone}");

    public static readonly ApiError ProjectNotFound = new("project.not_found", "Project not found");

    public static readonly ApiError LastProjectOrganizationCannotDeleted = new("organization.last_project_organization_cannot_deleted", "The last project of an organization cannot be deleted");

    public static ApiError ProjectNameTaken(object? name) =>
        new("organization.project_name_taken", $"A project named '{name}' already exists in this organization");
}
