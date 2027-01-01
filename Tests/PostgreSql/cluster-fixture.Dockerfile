# Offline test image. Run the bundled Python interpreter with its own loader so that
# PostgreSQL, MySQL and the self-contained Server keep the engine image's native libraries.
ARG ENGINE=postgres:18-bookworm
FROM python:3.12-slim AS harness
FROM ${ENGINE}
COPY --from=harness /usr/local/ /usr/local/
COPY --from=harness /usr/lib/x86_64-linux-gnu/ /opt/harness-lib/
ENTRYPOINT ["/bin/sh"]
