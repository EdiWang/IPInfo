# IPInfo 3.0 release preparation

## Breaking changes from 2.x

- Lookup routes return a single flat object with 16 fields. Detailed mode adds
  language and source diagnostics. The old array and combined area fields are
  removed.
- IPv4 and IPv6 are supported. Special addresses return their classification
  without a database lookup. Public lookups can return 422 or 503 based on
  provider support and availability.
- Forwarded addresses require configured trusted proxies by default. Review
  proxy settings before deploying.
- Named provider settings and managed version directories replace the old
  database configuration and updater. Existing files are left untouched.
  Configure fixed paths explicitly for operator-managed files.
- Readiness checks now use `/health/ready`. The container runs as UID 1654 and
  requires a writable managed data directory.
- OpenAPI JSON is available at `/openapi/v3.json`. Interactive documentation is
  no longer provided.

See [README.md](README.md) for configuration and deployment and
[DATA-LICENSES.md](DATA-LICENSES.md) for data terms.

## Publication and rollback

Official publication requires an authorized manual run of **Publish official
image** on `master`. Configure the `registry-release` environment with required
reviewers and the ACR credential before use. The workflow verifies the build,
tests and Compose files, then publishes the project version and major tag to
`ediwang.azurecr.io/ipinfo`. It leaves `latest` unchanged.

The previous workflow on `master` publishes `latest` on pushes until the
workflow changes are merged. Review the cutover before merging.

Changing `latest` requires separate authorization. Before promotion, verify
that the existing image is the intended 2.x rollback image, record its digest,
and preserve it under an identifiable 2.x tag. Verify the rollback tag resolves
to that same digest before moving `latest` to the approved 3.x digest. Retain
the recorded digests and these breaking changes with the release record.
Compose defaults to `3`. Use the preserved 2.x image and its matching
configuration for rollback, keeping the 3.0 data directory intact.
