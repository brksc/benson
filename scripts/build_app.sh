#!/bin/zsh
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
APP_NAME="Benson"
SWIFT_EXEC_NAME="Jarvis"
BUNDLE_ID="com.kenveroworks.benson"
APP_DIR="${ROOT_DIR}/build/${APP_NAME}.app"

# Automatic updates (docs/auto-updates.md): where new releases are announced, and the public key that has to have
# signed them. A build made before the key is set never updates itself.
UPDATE_FEED_URL="https://github.com/kenveroworks/benson/releases/latest/download/appcast.xml"
UPDATE_KEY_FILE="${ROOT_DIR}/Resources/update-public-key.txt"

# scripts/update_rehearsal.py only: the updater alone, under its own bundle ID, with a throwaway key and a local feed.
# The app people get never contains it.
if [[ -n "${BENSON_UPDATE_REHEARSAL_DIR:-}" ]]; then
  SWIFT_EXEC_NAME="BensonUpdateRehearsal"
  BUNDLE_ID="com.kenveroworks.benson.updatetest"
  APP_DIR="${BENSON_UPDATE_REHEARSAL_DIR}/build/${APP_NAME}.app"
  UPDATE_FEED_URL="${BENSON_UPDATE_REHEARSAL_FEED}"
  UPDATE_KEY_FILE="${BENSON_UPDATE_REHEARSAL_DIR}/public-key.txt"
fi
CONTENTS_DIR="${APP_DIR}/Contents"
MACOS_DIR="${CONTENTS_DIR}/MacOS"
ENTITLEMENTS_PATH="${ROOT_DIR}/Resources/Jarvis.entitlements"

RAW_VERSION="${1:-${BENSON_VERSION:-}}"
if [[ -z "${RAW_VERSION}" && "${GITHUB_REF_NAME:-}" == v[0-9]* ]]; then
  RAW_VERSION="${GITHUB_REF_NAME#v}"
fi
BUNDLE_SHORT_VERSION="${RAW_VERSION#v}"
BUNDLE_SHORT_VERSION="${BUNDLE_SHORT_VERSION:-0.5.14}"
# Updates compare CFBundleVersion, so it is the version itself: a build number could rank an older release above a
# newer one.
BUNDLE_VERSION="${BUNDLE_SHORT_VERSION%%[-+]*}"

UPDATE_PUBLIC_KEY="$(grep -v '^[[:space:]]*#' "${UPDATE_KEY_FILE}" | tr -d '[:space:]' || true)"
# Your own changed copy: it never updates itself to the original app (.github/workflows/build-personal.yml).
if [[ "${BENSON_PERSONAL_BUILD:-0}" == "1" ]]; then UPDATE_PUBLIC_KEY=""; fi
if [[ -n "${UPDATE_PUBLIC_KEY}" && ! "${UPDATE_PUBLIC_KEY}" =~ ^[A-Za-z0-9+/]{43}=$ ]]; then
  echo "error: ${UPDATE_KEY_FILE} does not hold an Ed25519 public key (44 characters of base64)." >&2
  exit 1
fi

echo "Building ${APP_NAME} ${BUNDLE_SHORT_VERSION} (${BUNDLE_VERSION}) (release, Apple Silicon)..."
cd "${ROOT_DIR}"
BUILD_SCRATCH="${BENSON_BUILD_PATH:-${JARVIS_BUILD_PATH:-${ROOT_DIR}/.build}}"
SWIFT_EXTRA_ARGS=()
if [[ "${JARVIS_DISABLE_SPM_SANDBOX:-0}" == "1" ]]; then
  SPM_CACHE="${BUILD_SCRATCH}/spm-cache"
  mkdir -p "${SPM_CACHE}"
  chmod 700 "${SPM_CACHE}"
  SWIFT_EXTRA_ARGS+=(--disable-sandbox --cache-path "${SPM_CACHE}")
fi
if [[ -n "${BENSON_BUILD_JOBS:-}" ]]; then SWIFT_EXTRA_ARGS+=(-j "${BENSON_BUILD_JOBS}"); fi
swift build -c release --scratch-path "${BUILD_SCRATCH}" "${SWIFT_EXTRA_ARGS[@]}"

BIN_PATH="${BUILD_SCRATCH}/release/${SWIFT_EXEC_NAME}"
if [[ ! -f "${BIN_PATH}" ]]; then
  echo "Release binary not found at ${BIN_PATH}" >&2
  exit 1
fi

rm -rf "${APP_DIR}"
mkdir -p "${MACOS_DIR}" "${CONTENTS_DIR}/Resources"
cp "${BIN_PATH}" "${MACOS_DIR}/${APP_NAME}"
chmod +x "${MACOS_DIR}/${APP_NAME}"

# Copy macOS AppIcon.icns so Jarvis has a crisp native icon in Accessibility, Dock & Finder
if [[ -f "${ROOT_DIR}/Resources/AppIcon.icns" ]]; then
  cp "${ROOT_DIR}/Resources/AppIcon.icns" "${CONTENTS_DIR}/Resources/AppIcon.icns"
fi

# Bundle third-party license notices (MIT, Apache 2.0, BSD-2-Clause)
if [[ -d "${ROOT_DIR}/Resources/LICENSES" ]]; then
  mkdir -p "${CONTENTS_DIR}/Resources/LICENSES"
  cp -R "${ROOT_DIR}/Resources/LICENSES/." "${CONTENTS_DIR}/Resources/LICENSES/"
fi

# Bundle zero-Python native Earlybird-29M weights & tokenizer (~17.6 MB, MIT) if staged
if [[ -f "${ROOT_DIR}/Resources/Earlybird/earlybird.safetensors" ]]; then
  mkdir -p "${CONTENTS_DIR}/Resources/Earlybird"
  cp "${ROOT_DIR}/Resources/Earlybird/earlybird.safetensors" "${CONTENTS_DIR}/Resources/Earlybird/"
  cp "${ROOT_DIR}/Resources/Earlybird/config.json" "${CONTENTS_DIR}/Resources/Earlybird/"
  cp "${ROOT_DIR}/Resources/Earlybird/tokenizer.json" "${CONTENTS_DIR}/Resources/Earlybird/"
fi

# Bundle the shared voice data (control words, wake and endpoint constants, golden vectors).
# The app falls back to its built-in copy if these are missing, so this never blocks a build.
if [[ -d "${ROOT_DIR}/Resources/Shared" ]]; then
  mkdir -p "${CONTENTS_DIR}/Resources/Shared"
  cp "${ROOT_DIR}/Resources/Shared/"*.json "${CONTENTS_DIR}/Resources/Shared/"
fi

# Bundle standalone zero-Python Darian voice binaries (pico / nano / clear) if staged inside repo Resources/Darian
HELPERS_DIR="${CONTENTS_DIR}/Helpers"
mkdir -p "${HELPERS_DIR}"
for tier in pico nano clear; do
  if [[ -x "${ROOT_DIR}/Resources/Darian/darian-${tier}" ]]; then
    cp "${ROOT_DIR}/Resources/Darian/darian-${tier}" "${HELPERS_DIR}/darian-${tier}"
    chmod +x "${HELPERS_DIR}/darian-${tier}"
  fi
done

# Optional local click model runtime: llama-server built from a pinned llama.cpp release
# (scripts/build_llama_server.sh, cached in Vendor/llama.cpp). Without it the app works as before and
# Settings says the runtime is not included. CI builds (CI=true) and BENSON_REQUIRE_LLAMA_SERVER=1 fail
# instead, so a release never ships without it by accident. BENSON_SKIP_LLAMA_SERVER=1 leaves it out.
REQUIRE_LLAMA_SERVER="${BENSON_REQUIRE_LLAMA_SERVER:-${CI:+1}}"
if [[ "${BENSON_SKIP_LLAMA_SERVER:-0}" != "1" ]]; then
  LLAMA_SERVER_BIN=""
  if zsh "${ROOT_DIR}/scripts/build_llama_server.sh"; then
    LLAMA_SERVER_BIN="$(zsh "${ROOT_DIR}/scripts/build_llama_server.sh" --print)"
  fi
  if [[ -n "${LLAMA_SERVER_BIN}" && -x "${LLAMA_SERVER_BIN}" ]]; then
    cp "${LLAMA_SERVER_BIN}" "${HELPERS_DIR}/llama-server"
    chmod 755 "${HELPERS_DIR}/llama-server"
    if [[ -d "$(dirname "${LLAMA_SERVER_BIN}")/licenses" ]]; then
      mkdir -p "${CONTENTS_DIR}/Resources/LICENSES/llama.cpp"
      cp "$(dirname "${LLAMA_SERVER_BIN}")/licenses/"* "${CONTENTS_DIR}/Resources/LICENSES/llama.cpp/"
    fi
  elif [[ "${REQUIRE_LLAMA_SERVER}" == "1" ]]; then
    echo "error: llama-server could not be built, and this build requires it." >&2
    exit 1
  else
    echo "warning: llama-server could not be built; the local click model is unavailable in this build." >&2
  fi
fi

# Sparkle installs updates (Sources/Jarvis/App/AppUpdater.swift). Its XPC services are only for sandboxed apps.
SPARKLE_SOURCE="${BUILD_SCRATCH}/release/Sparkle.framework"
if [[ ! -d "${SPARKLE_SOURCE}" ]]; then
  echo "error: Sparkle.framework was not built (${SPARKLE_SOURCE})." >&2
  exit 1
fi
SPARKLE_DIR="${CONTENTS_DIR}/Frameworks/Sparkle.framework"
mkdir -p "${CONTENTS_DIR}/Frameworks"
ditto "${SPARKLE_SOURCE}" "${SPARKLE_DIR}"
rm -rf "${SPARKLE_DIR}/XPCServices" "${SPARKLE_DIR}/Versions/B/XPCServices" \
  "${SPARKLE_DIR}/Headers" "${SPARKLE_DIR}/Versions/B/Headers" \
  "${SPARKLE_DIR}/PrivateHeaders" "${SPARKLE_DIR}/Versions/B/PrivateHeaders" \
  "${SPARKLE_DIR}/Modules" "${SPARKLE_DIR}/Versions/B/Modules"

# The strictest checks Sparkle has: the feed and the archive must both be signed with the key above, before anything
# is unpacked. Nothing can stand in for that signature (not a matching Apple signature, not time passing), the feed
# must be Benson's, and installer packages are refused. No system profile is ever sent. Checking is off until the user
# says yes in Benson; leaving that key out would make Sparkle show a question of its own.
UPDATE_PLIST=""
if [[ "${BENSON_PERSONAL_BUILD:-0}" == "1" ]]; then
  UPDATE_PLIST="  <key>BensonPersonalBuild</key>
  <true/>"
fi
if [[ -n "${UPDATE_PUBLIC_KEY}" ]]; then
  UPDATE_PLIST="  <key>SUFeedURL</key>
  <string>${UPDATE_FEED_URL}</string>
  <key>SUPublicEDKey</key>
  <string>${UPDATE_PUBLIC_KEY}</string>
  <key>SURequireSignedFeed</key>
  <true/>
  <key>SURequireFeedBundleIdentifier</key>
  <true/>
  <key>SUSignedFeedFailureExpirationInterval</key>
  <integer>0</integer>
  <key>SUVerifyUpdateBeforeExtraction</key>
  <true/>
  <key>SUAllowsKeyRotationBeforeExtraction</key>
  <false/>
  <key>SUAllowsPackageUpdates</key>
  <false/>
  <key>SUEnableAutomaticChecks</key>
  <false/>
  <key>SUAutomaticallyUpdate</key>
  <false/>
  <key>SUScheduledCheckInterval</key>
  <integer>86400</integer>
  <key>SUEnableSystemProfiling</key>
  <false/>"
else
  echo "warning: no public key in ${UPDATE_KEY_FILE}; this build will not update itself." >&2
fi

cat > "${CONTENTS_DIR}/Info.plist" << EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleExecutable</key>
  <string>Benson</string>
  <key>CFBundleIconFile</key>
  <string>AppIcon</string>
  <key>CFBundleIdentifier</key>
  <string>${BUNDLE_ID}</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>Benson</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${BUNDLE_SHORT_VERSION}</string>
  <key>CFBundleVersion</key>
  <string>${BUNDLE_VERSION}</string>
  <key>LSMinimumSystemVersion</key>
  <string>14.0</string>
  <key>LSUIElement</key>
  <true/>
  <key>NSMicrophoneUsageDescription</key>
  <string>Benson listens for your wake word and voice commands.</string>
  <key>NSSpeechRecognitionUsageDescription</key>
  <string>Benson uses on-device speech recognition for wake word and command transcription.</string>
  <key>NSAppleEventsUsageDescription</key>
  <string>Benson uses AppleScript to control macOS apps and reuse browser tabs quickly without clicking.</string>
  <key>NSScreenCaptureUsageDescription</key>
  <string>Benson captures screen frames only when needed to see visual UIs and perform on-device OCR.</string>
  <key>NSAudioCaptureUsageDescription</key>
  <string>Benson optionally listens to laptop speaker output only to cancel media echo from your microphone.</string>
${UPDATE_PLIST}
</dict>
</plist>
EOF

# Valid code-signing identities, one per line as "<SHA-1> <name>".
VALID_IDENTITIES="$(security find-identity -v -p codesigning 2>/dev/null \
  | sed -nE 's/^[[:space:]]*[0-9]+\)[[:space:]]+([0-9A-Fa-f]{40})[[:space:]]+"(.+)"[[:space:]]*$/\1 \2/p' || true)"

# When the certificate with this SHA-1 stops being valid, in seconds since 1970 (0 if unknown).
cert_expiry() {
  local sha="$1" name="$2" pem end
  pem="$(security find-certificate -a -Z -p -c "${name}" 2>/dev/null | awk -v want="${sha:u}" '
    /^SHA-1 hash:/ { keep = (toupper($3) == want); next }
    /hash:/ { next }
    keep { print }
    /-----END CERTIFICATE-----/ { keep = 0 }
  ')"
  [[ -n "${pem}" ]] || { echo 0; return; }
  end="$(print -r -- "${pem}" | openssl x509 -noout -enddate 2>/dev/null | sed -e 's/^notAfter=//' | tr -s ' ')"
  [[ -n "${end}" ]] || { echo 0; return; }
  date -j -u -f '%b %d %T %Y %Z' "${end}" +%s 2>/dev/null || echo 0
}

# Of the valid identities whose name contains $1, the one whose certificate expires last, as
# "<SHA-1> <name>" (empty when none match). A Mac can hold several Developer ID certificates, for
# example an old team's next to the current one: the newest is the one to use.
pick_identity() {
  local wanted="$1" line sha name expiry best="" best_expiry=-1
  while IFS= read -r line; do
    [[ -n "${line}" ]] || continue
    sha="${line%% *}"
    name="${line#* }"
    [[ "${name}" == *"${wanted}"* ]] || continue
    expiry="$(cert_expiry "${sha}" "${name}")"
    if (( expiry > best_expiry )); then
      best_expiry="${expiry}"
      best="${sha} ${name}"
    fi
  done <<< "${VALID_IDENTITIES}"
  print -r -- "${best}"
}

# BENSON_SIGN_IDENTITY wins when it is set: a name (or part of one, the newest match is used), a
# SHA-1, or "-" for ad-hoc. Otherwise the newest Developer ID Application identity, then a local
# development certificate, then ad-hoc. SIGN_REF is what codesign gets (a SHA-1 when the identity
# was looked up, so two certificates with similar names are never ambiguous); SIGN_NAME is shown.
SIGN_IDENTITY="${BENSON_SIGN_IDENTITY:-${JARVIS_SIGN_IDENTITY:-}}"
SIGN_REF=""
SIGN_NAME=""
if [[ -n "${SIGN_IDENTITY}" ]]; then
  if [[ "${SIGN_IDENTITY}" == "-" ]]; then
    SIGN_REF="-"
  elif [[ "${SIGN_IDENTITY}" =~ ^[0-9A-Fa-f]{40}$ ]]; then
    SIGN_REF="${SIGN_IDENTITY}"
    SIGN_NAME="$(print -r -- "${VALID_IDENTITIES}" | awk -v want="${SIGN_IDENTITY:u}" 'toupper($1) == want { $1 = ""; sub(/^ /, ""); print; exit }')"
  else
    PICKED="$(pick_identity "${SIGN_IDENTITY}")"
    if [[ -n "${PICKED}" ]]; then
      SIGN_REF="${PICKED%% *}"
      SIGN_NAME="${PICKED#* }"
    else
      # Not among the valid identities (an untrusted self-signed certificate, say): codesign decides.
      SIGN_REF="${SIGN_IDENTITY}"
      SIGN_NAME="${SIGN_IDENTITY}"
    fi
  fi
else
  PICKED="$(pick_identity "Developer ID Application:")"
  if [[ -z "${PICKED}" ]]; then PICKED="$(pick_identity "Benson Local Dev")"; fi
  if [[ -z "${PICKED}" ]]; then PICKED="$(pick_identity "Jarvis Local Dev")"; fi
  if [[ -n "${PICKED}" ]]; then
    SIGN_REF="${PICKED%% *}"
    SIGN_NAME="${PICKED#* }"
  else
    SIGN_REF="-"
  fi
fi

if [[ "${SIGN_REF}" == "-" ]]; then
  echo "Signing with identity: - (ad-hoc, Hardened Runtime)"
  SIGN_ARGS=(--force --options runtime --sign "-")
  HELPER_SIGN_ARGS=(--force --options runtime --sign "-")
else
  echo "Signing with identity: ${SIGN_NAME:-${SIGN_REF}} (Hardened Runtime)"
  SIGN_ARGS=(--force --options runtime --sign "${SIGN_REF}")
  HELPER_SIGN_ARGS=(--force --options runtime --sign "${SIGN_REF}")
  # Developer ID signatures carry a secure timestamp, which notarization requires.
  if [[ "${SIGN_NAME}" == "Developer ID Application:"* || "${BENSON_SIGN_TIMESTAMP:-0}" == "1" ]]; then
    SIGN_ARGS+=(--timestamp)
    HELPER_SIGN_ARGS+=(--timestamp)
  fi
fi
# The Hardened Runtime loads a framework only when it has the app's Team ID. Ad-hoc and self-signed certificates have
# none, so those local builds switch that one check off. Developer ID builds, which releases are, keep it.
if [[ "${SIGN_NAME}" != "Developer ID Application:"* ]]; then
  LOCAL_ENTITLEMENTS="$(mktemp "${TMPDIR:-/tmp}/benson-entitlements.XXXXXX")"
  cp "${ENTITLEMENTS_PATH}" "${LOCAL_ENTITLEMENTS}"
  /usr/libexec/PlistBuddy -c "Add :com.apple.security.cs.disable-library-validation bool true" "${LOCAL_ENTITLEMENTS}"
  ENTITLEMENTS_PATH="${LOCAL_ENTITLEMENTS}"
fi
SIGN_ARGS+=(--entitlements "${ENTITLEMENTS_PATH}")

# Sign nested helper binaries FIRST (required for Hardened Runtime & Gatekeeper verification), with the
# same identity as the app. llama-server needs no entitlements.
for helper in "${HELPERS_DIR}"/darian-*(N) "${HELPERS_DIR}"/llama-server(N); do
  codesign "${HELPER_SIGN_ARGS[@]}" "${helper}"
done

# Sparkle's own programs, from the inside out. They need no entitlements.
codesign "${HELPER_SIGN_ARGS[@]}" "${SPARKLE_DIR}/Versions/B/Autoupdate"
codesign "${HELPER_SIGN_ARGS[@]}" "${SPARKLE_DIR}/Versions/B/Updater.app"
codesign "${HELPER_SIGN_ARGS[@]}" "${SPARKLE_DIR}"

codesign "${SIGN_ARGS[@]}" "${APP_DIR}"
rm -f "${LOCAL_ENTITLEMENTS:-}"

# Verify the seal. A self-signed release certificate (scripts/make_signing_cert.sh) can be reported
# as "not trusted" on a machine that has never seen it, even though the signature is intact and the
# designated requirement is stable. Only that one finding is tolerated, and only when the caller
# asks for it (the release workflow does, after probing the certificate).
VERIFY_LOG="$(mktemp "${TMPDIR:-/tmp}/benson-verify.XXXXXX")"
if ! codesign --verify --strict --deep "${APP_DIR}" > "${VERIFY_LOG}" 2>&1; then
  if [[ "${BENSON_ALLOW_UNTRUSTED_SIGNER:-0}" == "1" && "${SIGN_IDENTITY}" != "-" ]] \
     && grep -q "CSSMERR_TP_NOT_TRUSTED" "${VERIFY_LOG}"; then
    echo "warning: signature is intact, but the signing certificate is not trusted on this machine."
  else
    cat "${VERIFY_LOG}" >&2
    rm -f "${VERIFY_LOG}"
    echo "Signature verification failed for ${APP_DIR}" >&2
    exit 1
  fi
fi
rm -f "${VERIFY_LOG}"

echo "Built & verified: ${APP_DIR}"
ls -lh "${MACOS_DIR}/${APP_NAME}"
