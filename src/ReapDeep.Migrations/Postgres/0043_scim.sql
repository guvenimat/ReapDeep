CREATE TABLE scim_tokens (
    id              BIGSERIAL PRIMARY KEY,
    organization_id BIGINT      NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
    name            TEXT        NOT NULL,
    token_hash      TEXT        NOT NULL UNIQUE,
    prefix          TEXT        NOT NULL,
    created_by      BIGINT      REFERENCES users(id) ON DELETE SET NULL,
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    last_used_at    TIMESTAMPTZ,
    revoked_at      TIMESTAMPTZ
);

CREATE INDEX ON scim_tokens (organization_id);

CREATE TABLE scim_users (
    organization_id BIGINT      NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
    user_id         BIGINT      NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    external_id     TEXT,
    active          BOOLEAN     NOT NULL DEFAULT true,
    role            TEXT        NOT NULL CHECK (role IN ('editor', 'viewer')),
    created_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at      TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (organization_id, user_id)
);

CREATE UNIQUE INDEX scim_users_organization_external ON scim_users (organization_id, external_id) WHERE external_id IS NOT NULL;
