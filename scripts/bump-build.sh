#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
BUILD_FILE="${REPO_ROOT}/BUILD_NUMBER"

current=0
if [[ -f "${BUILD_FILE}" ]]; then
  raw="$(tr -d '[:space:]' < "${BUILD_FILE}")"
  if [[ "${raw}" =~ ^[0-9]+$ ]]; then
    current="${raw}"
  fi
fi

next=$((current + 1))
printf '%s\n' "${next}" > "${BUILD_FILE}"
echo "${next}"
