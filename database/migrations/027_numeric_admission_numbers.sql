-- Short numeric admission numbers: year then a running number per institution, for example 20260001.
-- One row per institution and year holds the last number issued.
-- Students registered before this migration keep the admission number already issued to them.
CREATE TABLE IF NOT EXISTS admission_number_counters (
 tenant_id CHAR(36) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
 admission_year SMALLINT UNSIGNED NOT NULL,
 last_number INT UNSIGNED NOT NULL,
 PRIMARY KEY (tenant_id,admission_year),
 CONSTRAINT fk_admission_counter_tenant FOREIGN KEY (tenant_id) REFERENCES tenants(id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

INSERT INTO schema_migrations(version) VALUES ('027_numeric_admission_numbers')
ON DUPLICATE KEY UPDATE version=VALUES(version);
