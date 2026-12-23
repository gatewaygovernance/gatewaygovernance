#!/usr/bin/env bash
# Creates each service's PostgreSQL role for its workload identity and gives it its database. Runs as a Kubernetes Job
# under the db-bootstrap workload identity (the server's Entra administrator), because the server has no public
# endpoint. Idempotent.
#
# Usage: bootstrap-databases.sh <environment>
#   Reads out/<environment>/outputs.json (deploy.sh). Needs kubectl access to the cluster (az aks get-credentials,
#   kubelogin) and mirrors the PostgreSQL client image into the platform registry.
set -euo pipefail

env="${1:?environment}"
# shellcheck source=lib.sh
source "$(dirname "$0")/lib.sh"
load_outputs "$env"
pg="$(out postgresHost)"
tenant="$(out tenantId)"
admin="$(out workloadIdentities.dbBootstrap.name)"
adminClient="$(out workloadIdentities.dbBootstrap.clientId)"

# Third-party images come from the platform registry, never straight from a public one (the firewall allows none).
postgresImage="$(mirror postgres-client)"
azureCliImage="$(mirror azure-cli)"

# <database> <workload key>: the workload's identity owns the database (migrations create its schema).
roles=""
for pair in registry:registry observability:observability llm_budgets:llmGateway; do
  db="${pair%%:*}"; key="${pair##*:}"
  name="$(out "workloadIdentities.$key.name")"
  oid="$(out "workloadIdentities.$key.principalId")"
  roles+="
DO \$\$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '$name') THEN
    PERFORM pgaadauth_create_principal_with_oid('$name', '$oid', 'service', false, false);
  END IF;
END \$\$;
GRANT \"$name\" TO CURRENT_USER;
ALTER DATABASE $db OWNER TO \"$name\";
REVOKE \"$name\" FROM CURRENT_USER;
REVOKE ALL ON DATABASE $db FROM PUBLIC;"
done

kubectl apply -f - <<EOF
apiVersion: v1
kind: Namespace
metadata:
  name: platform-bootstrap
  labels: { pod-security.kubernetes.io/enforce: restricted }
---
apiVersion: v1
kind: ServiceAccount
metadata:
  name: db-bootstrap
  namespace: platform-bootstrap
  annotations:
    azure.workload.identity/client-id: "$adminClient"
    azure.workload.identity/tenant-id: "$tenant"
automountServiceAccountToken: false
---
apiVersion: v1
kind: ConfigMap
metadata:
  name: db-bootstrap
  namespace: platform-bootstrap
data:
  roles.sql: |
$(echo "$roles" | sed 's/^/    /')
EOF

kubectl -n platform-bootstrap delete job db-bootstrap --ignore-not-found
kubectl apply -f - <<EOF
apiVersion: batch/v1
kind: Job
metadata:
  name: db-bootstrap
  namespace: platform-bootstrap
spec:
  backoffLimit: 2
  ttlSecondsAfterFinished: 3600
  template:
    metadata:
      labels: { azure.workload.identity/use: "true" }
    spec:
      serviceAccountName: db-bootstrap
      restartPolicy: Never
      securityContext: { runAsNonRoot: true, runAsUser: 70, seccompProfile: { type: RuntimeDefault } }
      volumes:
        - { name: token, emptyDir: { medium: Memory } }
        - { name: sql, configMap: { name: db-bootstrap } }
        - { name: home, emptyDir: {} }
      initContainers:
        - name: token
          image: $azureCliImage
          env: [ { name: HOME, value: /home/az } ]
          command: [ sh, -c ]
          args:
            - >-
              az login --service-principal -u "\$AZURE_CLIENT_ID" -t "\$AZURE_TENANT_ID"
              --federated-token "\$(cat \$AZURE_FEDERATED_TOKEN_FILE)" --allow-no-subscriptions --output none &&
              az account get-access-token --resource-type oss-rdbms --query accessToken -o tsv > /token/pg &&
              cp "\$(python3 -c 'import certifi; print(certifi.where())' 2>/dev/null || echo /etc/pki/tls/certs/ca-bundle.crt)" /token/ca.pem
          securityContext: { allowPrivilegeEscalation: false, capabilities: { drop: [ALL] } }
          volumeMounts: [ { name: token, mountPath: /token }, { name: home, mountPath: /home/az } ]
      containers:
        - name: roles
          image: $postgresImage
          command: [ sh, -c ]
          args:
            - >-
              PGPASSWORD="\$(cat /token/pg)" psql -v ON_ERROR_STOP=1
              "host=$pg dbname=postgres user=$admin sslmode=verify-full sslrootcert=/token/ca.pem" -f /sql/roles.sql
          securityContext: { allowPrivilegeEscalation: false, readOnlyRootFilesystem: true, capabilities: { drop: [ALL] } }
          volumeMounts: [ { name: token, mountPath: /token, readOnly: true }, { name: sql, mountPath: /sql, readOnly: true } ]
EOF

kubectl -n platform-bootstrap wait --for=condition=complete job/db-bootstrap --timeout=10m
kubectl -n platform-bootstrap logs job/db-bootstrap -c roles
echo "== Done. Next: scripts/install-cluster.sh $env"
