# Keep the stock PG17 Alpine runtime and entrypoint: changing libc can invalidate text indexes.
# This donor provides pgvector 0.8.7 built for Alpine PostgreSQL 17.12.
FROM timescale/timescaledb@sha256:5e9d87b4a007faff6d15c1c9cef8dfecdb7a178a5dcc5cc01aac942504c97764 AS pgvector
FROM postgres:17-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325

COPY --from=pgvector /usr/local/lib/postgresql/vector.so /usr/local/lib/postgresql/
COPY --from=pgvector /usr/local/share/postgresql/extension/vector* /usr/local/share/postgresql/extension/
