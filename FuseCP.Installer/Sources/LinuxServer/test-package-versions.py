#!/usr/bin/env python3
import functools
import itertools
import pathlib
import subprocess
import sys

converter = pathlib.Path(__file__).with_name("package-version.sh")


def convert(version):
    return subprocess.check_output(["bash", str(converter), version], text=True).strip()


def compare_identifiers(left, right):
    left_numeric = left.isdigit()
    right_numeric = right.isdigit()
    if left_numeric and right_numeric:
        return (int(left) > int(right)) - (int(left) < int(right))
    if left_numeric != right_numeric:
        return -1 if left_numeric else 1
    return (left > right) - (left < right)


def compare_prereleases(left, right):
    for left_part, right_part in zip(left.split("."), right.split(".")):
        comparison = compare_identifiers(left_part, right_part)
        if comparison:
            return comparison
    return (len(left.split(".")) > len(right.split("."))) - (
        len(left.split(".")) < len(right.split("."))
    )


def assert_native_order(left, right):
    if subprocess.run(["dpkg", "--compare-versions", left, "lt", right]).returncode != 0:
        raise AssertionError(f"Debian order is wrong: {left} >= {right}")
    expression = f'%{{lua:print(rpm.vercmp("{left}", "{right}"))}}'
    result = subprocess.check_output(["rpm", "--eval", expression], text=True).strip()
    if result != "-1":
        raise AssertionError(f"RPM order is wrong: {left} >= {right} ({result})")


identifiers = [
    "0", "1", "2", "9", "10", "99", "100", "-", "--", "-0", "0-", "0A",
    "A", "A-", "A0", "Aa", "Z", "a", "a-", "a0", "aa", "beta", "beta-1",
]
prereleases = identifiers + [f"{first}.{second}" for first, second in itertools.product(identifiers, repeat=2)]
prereleases.sort(key=functools.cmp_to_key(compare_prereleases))
native_versions = [convert(f"1.2.3-{prerelease}") for prerelease in prereleases]
if len(set(native_versions)) != len(native_versions):
    raise AssertionError("Distinct prereleases mapped to the same native version")
for left, right in zip(native_versions, native_versions[1:]):
    assert_native_order(left, right)

canonical = [
    "1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta",
    "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0",
    "1.0.1-0", "1.0.1", "1.1.0", "2.0.0",
]
for left, right in zip(canonical, canonical[1:]):
    assert_native_order(convert(left), convert(right))

for invalid in ["1.2.3-01", "1.2.3-alpha.01", "1.2.3-a..b", "1.2.3-", "1.2.3+build", "v1.2.3", "65535.0.0"]:
    result = subprocess.run(["bash", str(converter), invalid], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode == 0:
        raise AssertionError(f"Invalid normalized version was accepted: {invalid}")

print(f"Verified {len(prereleases)} prereleases and canonical release ordering with Debian and RPM.")
