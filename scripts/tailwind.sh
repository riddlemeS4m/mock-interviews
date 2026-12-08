#!/usr/bin/env bash

set -euo pipefail

readonly TAILWIND_VERSION="4.3.5"
readonly SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly REPOSITORY_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
readonly INPUT_FILE="${REPOSITORY_ROOT}/mock-interviews/Styles/tailwind.css"
readonly OUTPUT_FILE="${REPOSITORY_ROOT}/mock-interviews/wwwroot/css/tailwind.css"

usage() {
    echo "Usage: $0 {install|build|watch|version}" >&2
}

resolve_asset() {
    local os architecture
    os="$(uname -s)"
    architecture="$(uname -m)"

    case "${os}/${architecture}" in
        Darwin/arm64)
            TAILWIND_ASSET="tailwindcss-macos-arm64"
            TAILWIND_SHA256="f3f4f5d1727e2b693b8f1c9a1492b5dd87008c86ea286bee1589cb458e6235fc"
            ;;
        Darwin/x86_64)
            TAILWIND_ASSET="tailwindcss-macos-x64"
            TAILWIND_SHA256="a63702686a3ed048b3135d84a73be49ea9d47f880c9b20e54b3ef60934ad8cdf"
            ;;
        Linux/aarch64|Linux/arm64)
            TAILWIND_ASSET="tailwindcss-linux-arm64"
            TAILWIND_SHA256="ffcd0d21dbd7c605dc12743ff0c0b47debc963c86b399674084c1c8f2c96ecad"
            ;;
        Linux/x86_64|Linux/amd64)
            TAILWIND_ASSET="tailwindcss-linux-x64"
            TAILWIND_SHA256="e47695cee3f0d90623a91f3939b08bdee610eb5ad99340adff9d4145b284d6cc"
            ;;
        *)
            echo "Unsupported Tailwind CLI platform: ${os}/${architecture}" >&2
            exit 1
            ;;
    esac
}

sha256_file() {
    if command -v shasum >/dev/null 2>&1; then
        shasum -a 256 "$1" | awk '{ print $1 }'
    elif command -v sha256sum >/dev/null 2>&1; then
        sha256sum "$1" | awk '{ print $1 }'
    else
        echo "A SHA-256 utility (shasum or sha256sum) is required." >&2
        exit 1
    fi
}

resolve_cache_root() {
    if [[ -n "${TAILWIND_CACHE_DIR:-}" ]]; then
        printf '%s\n' "${TAILWIND_CACHE_DIR}"
    elif [[ -n "${XDG_CACHE_HOME:-}" ]]; then
        printf '%s\n' "${XDG_CACHE_HOME}/mock-interviews"
    elif [[ -n "${HOME:-}" ]]; then
        printf '%s\n' "${HOME}/.cache/mock-interviews"
    else
        printf '%s\n' "${REPOSITORY_ROOT}/.tools"
    fi
}

install_tailwind() {
    resolve_asset

    local cache_root version_directory executable actual_sha temporary_file download_url
    cache_root="$(resolve_cache_root)"
    version_directory="${cache_root}/tailwindcss/${TAILWIND_VERSION}"
    executable="${version_directory}/${TAILWIND_ASSET}"

    if [[ -x "${executable}" ]]; then
        actual_sha="$(sha256_file "${executable}")"
        if [[ "${actual_sha}" == "${TAILWIND_SHA256}" ]]; then
            printf '%s\n' "${executable}"
            return
        fi

        echo "Cached Tailwind CLI checksum does not match; downloading a verified copy." >&2
    fi

    mkdir -p "${version_directory}"
    temporary_file="$(mktemp "${version_directory}/download.XXXXXX")"
    download_url="https://github.com/tailwindlabs/tailwindcss/releases/download/v${TAILWIND_VERSION}/${TAILWIND_ASSET}"

    curl --fail --location --silent --show-error --retry 3 \
        --output "${temporary_file}" \
        "${download_url}"

    actual_sha="$(sha256_file "${temporary_file}")"
    if [[ "${actual_sha}" != "${TAILWIND_SHA256}" ]]; then
        echo "Tailwind CLI checksum verification failed." >&2
        rm -f "${temporary_file}"
        exit 1
    fi

    chmod 0755 "${temporary_file}"
    mv -f "${temporary_file}" "${executable}"
    printf '%s\n' "${executable}"
}

command="${1:-build}"

case "${command}" in
    install)
        install_tailwind >/dev/null
        echo "Tailwind CSS CLI v${TAILWIND_VERSION} is installed."
        ;;
    build)
        tailwind_executable="$(install_tailwind)"
        mkdir -p "$(dirname "${OUTPUT_FILE}")"
        "${tailwind_executable}" \
            --input "${INPUT_FILE}" \
            --output "${OUTPUT_FILE}" \
            --minify
        ;;
    watch)
        tailwind_executable="$(install_tailwind)"
        mkdir -p "$(dirname "${OUTPUT_FILE}")"
        exec "${tailwind_executable}" \
            --input "${INPUT_FILE}" \
            --output "${OUTPUT_FILE}" \
            --watch
        ;;
    version)
        echo "${TAILWIND_VERSION}"
        ;;
    *)
        usage
        exit 2
        ;;
esac
