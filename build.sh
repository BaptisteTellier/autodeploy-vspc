#!/usr/bin/env bash
# Builds the plugin package: UI, service, deployment engine (Go), then build/Autodeploy.Vspc.SeedIso.<version>.nupkg (signed when sign.p12 exists).
# Certificate: create_sign_certificate.ps1 creates a lab sign.p12 and sign.p12.password; for another certificate set SIGN_CERT_PASSWORD.
set -euo pipefail
cd "$(dirname "$0")"

rm -rf ./build

# Deployment engine (autodeploy-web, pinned submodule), built for Windows (the VSPC server).
[ -f ./engine/autodeploy-web/go.mod ] || git submodule update --init engine/autodeploy-web
ENGINE_COMMIT=$(git -C engine/autodeploy-web rev-parse --short HEAD)
# Go 1.26.12 or later: earlier toolchains have known vulnerabilities in the standard library.
(cd ./engine/autodeploy-web && GOTOOLCHAIN=go1.26.12+auto CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -trimpath \
  -ldflags "-s -w -X main.commit=$ENGINE_COMMIT" -o ../bin/autodeploy-web.exe ./cmd/autodeploy-web)

# UI (Node 24)
(cd ./src/UI && npm ci && npm run build:production)

# Service, manifest, REST specification and package (.NET SDK 10; the UI is built above)
dotnet build ./src/Service/AutodeployVspc.Service.csproj -t:VspcPack -c Release -p:SkipPluginUiBuild=true

CERT_PATH="sign.p12"
if [ ! -f "$CERT_PATH" ]; then
  echo "The package in ./build is NOT signed: $CERT_PATH not found. VSPC only installs signed packages." >&2
  exit 1
fi
# Password: SIGN_CERT_PASSWORD, else sign.p12.password (written by create_sign_certificate.ps1).
if [ -z "${SIGN_CERT_PASSWORD:-}" ] && [ -f sign.p12.password ]; then SIGN_CERT_PASSWORD=$(cat sign.p12.password); fi
if [ -z "${SIGN_CERT_PASSWORD:-}" ]; then
  echo "No signing password: set SIGN_CERT_PASSWORD, or create the lab certificate with create_sign_certificate.ps1." >&2
  exit 1
fi
dotnet nuget sign ./build/*.nupkg --certificate-path "$CERT_PATH" --certificate-password "$SIGN_CERT_PASSWORD" --timestamper http://timestamp.digicert.com
