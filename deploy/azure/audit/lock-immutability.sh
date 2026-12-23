#!/usr/bin/env bash
# Locks the audit archive's time-based immutability policy (plan item 4.9). IRREVERSIBLE: once locked, the retention
# period can only be extended and no blob can be deleted or overwritten until it expires (SEC 17a-4(f), HIPAA 164.316).
# Run only from the release pipeline after the change-approval gate, once per environment, after verifying the period.
#
#   lock-immutability.sh <resource-group> <storage-account> <expected-days>
set -euo pipefail

resource_group="$1"
account="$2"
expected_days="$3"

policy=$(az storage container immutability-policy show --resource-group "$resource_group" --account-name "$account" --container-name audit-archive --output json)
days=$(echo "$policy" | jq -r '.immutabilityPeriodSinceCreationInDays')
state=$(echo "$policy" | jq -r '.state')
etag=$(echo "$policy" | jq -r '.etag')

if [[ "$state" == "Locked" ]]; then
  echo "Immutability policy already locked ($days days)."
  exit 0
fi

if [[ "$days" -lt "$expected_days" ]]; then
  echo "Refusing to lock: policy has $days days, expected at least $expected_days." >&2
  exit 1
fi

az storage container immutability-policy lock --resource-group "$resource_group" --account-name "$account" --container-name audit-archive --if-match "$etag"
echo "Locked immutability policy at $days days."
