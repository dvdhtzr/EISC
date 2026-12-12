# Development/CI build only.
# Runtime dependency acquisition is prohibited.

FROM golang:1.24.8-bookworm AS build

ENV CGO_ENABLED=0 \
    GOTOOLCHAIN=local \
    GOSUMDB=sum.golang.org

RUN go install -p=4 github.com/minio/minio@RELEASE.2025-10-15T17-29-55Z

RUN go version -m /go/bin/minio

FROM debian:bookworm-slim

LABEL org.opencontainers.image.source="https://github.com/minio/minio"
LABEL org.opencontainers.image.version="RELEASE.2025-10-15T17-29-55Z"
LABEL org.opencontainers.image.licenses="AGPL-3.0-only"

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /go/bin/minio /usr/local/bin/minio

RUN mkdir -p /data /home/minio \
    && chown -R 10001:10001 /data /home/minio

ENV HOME=/home/minio \
    MINIO_UPDATE=off \
    MINIO_BROWSER=off

USER 10001:10001

EXPOSE 9000 9001

ENTRYPOINT ["/usr/local/bin/minio"]
CMD ["server", "/data", "--console-address", ":9001"]
