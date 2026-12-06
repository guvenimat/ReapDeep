CREATE TABLE organization_sso (
    organization_id         BIGINT      NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
    protocol                TEXT        NOT NULL CHECK (protocol IN ('oidc', 'saml')),
    enabled                 BOOLEAN     NOT NULL DEFAULT false,
    issuer                  TEXT,
    client_id               TEXT,
    client_secret_encrypted TEXT,
    default_role            TEXT        NOT NULL DEFAULT 'viewer' CHECK (default_role IN ('editor', 'viewer')),
    created_at              TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at              TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (organization_id, protocol)
);

CREATE TABLE organization_sso_domains (
    domain          TEXT   PRIMARY KEY CHECK (domain = lower(domain)),
    organization_id BIGINT NOT NULL REFERENCES organizations(id) ON DELETE CASCADE
);

ALTER TABLE organizations ADD COLUMN sso_enforced BOOLEAN NOT NULL DEFAULT false;

CREATE TABLE user_identities (
    id              BIGSERIAL   PRIMARY KEY,
    user_id         BIGINT      NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    organization_id BIGINT      NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
    protocol        TEXT        NOT NULL CHECK (protocol IN ('oidc', 'saml')),
    issuer          TEXT        NOT NULL,
    subject         TEXT        NOT NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_login_at   TIMESTAMPTZ,
    UNIQUE (organization_id, protocol, issuer, subject)
);
CREATE INDEX user_identities_user ON user_identities (user_id);

ALTER TABLE sessions ADD COLUMN auth_method TEXT NOT NULL DEFAULT 'password' CHECK (auth_method IN ('password', 'oidc', 'saml'));

ALTER TABLE users ADD COLUMN sso_only BOOLEAN NOT NULL DEFAULT false;
