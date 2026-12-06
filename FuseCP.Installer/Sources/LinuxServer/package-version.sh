#!/usr/bin/env bash
set -euo pipefail
export LC_ALL=C

if [ "$#" -ne 1 ]; then
    echo "Usage: package-version.sh NORMALIZED_RELEASE_VERSION" >&2
    exit 2
fi

version=$1
if [[ ! $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-([0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*))?$ ]]; then
    echo "Invalid normalized release version: $version" >&2
    exit 2
fi
major=${BASH_REMATCH[1]}
minor=${BASH_REMATCH[2]}
patch=${BASH_REMATCH[3]}
prerelease=${BASH_REMATCH[5]:-}
for part in "$major" "$minor" "$patch"; do
    if [ "${#part}" -gt 5 ] || [ "$part" -gt 65534 ]; then
        echo "Release version components must not exceed 65534." >&2
        exit 2
    fi
done
core="$major.$minor.$patch"
if [ -z "$prerelease" ]; then
    printf '%s\n' "$core"
    exit 0
fi

# Encode identifiers into letters only so Debian and RPM both use ASCII
# lexicographic ordering, including SemVer's numeric and prefix rules.
alphabet=bcdefghijklmnopq
encoded=
IFS=. read -r -a identifiers <<< "$prerelease"
for identifier in "${identifiers[@]}"; do
    if [[ $identifier =~ ^[0-9]+$ ]]; then
        if [ "${#identifier}" -gt 1 ] && [[ $identifier == 0* ]]; then
            echo "Numeric prerelease identifiers must not have leading zeroes." >&2
            exit 2
        fi
        encoded+=a
        for ((i = 0; i < ${#identifier}; i++)); do encoded+=b; done
        encoded+=a
        for ((i = 0; i < ${#identifier}; i++)); do
            digit=${identifier:i:1}
            encoded+=${alphabet:digit:1}
        done
    else
        encoded+=b
        for ((i = 0; i < ${#identifier}; i++)); do
            printf -v value '%d' "'${identifier:i:1}"
            encoded+=${alphabet:value/16:1}${alphabet:value%16:1}
        done
    fi
    encoded+=a
done
printf '%s~%s\n' "$core" "$encoded"
