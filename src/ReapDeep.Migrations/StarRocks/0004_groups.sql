USE analytics;

CREATE TABLE IF NOT EXISTS `groups` (
    project_id BIGINT       NOT NULL,
    group_type VARCHAR(40)  NOT NULL,
    group_key  VARCHAR(200) NOT NULL,
    properties JSON         NULL,
    updated_at DATETIME     NULL
)
PRIMARY KEY(project_id, group_type, group_key)
DISTRIBUTED BY HASH(project_id, group_type, group_key) BUCKETS 8
PROPERTIES (
    "replication_num" = "1",
    "compression" = "ZSTD"
);
