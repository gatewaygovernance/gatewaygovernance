{{/*
Common labels for the isolation policy.
*/}}
{{- define "iso.labels" -}}
app.kubernetes.io/name: mcp-server-isolation
app.kubernetes.io/managed-by: {{ .Release.Service }}
helm.sh/chart: {{ .Chart.Name }}-{{ .Chart.Version }}
mcp.example/control: server-isolation
{{- end }}

{{/*
Renders a port list (integers) as NetworkPolicy ports.
*/}}
{{- define "iso.ports" -}}
{{- range $i, $port := . }}
{{- if $i }}{{ "\n" }}{{ end }}- { port: {{ $port }}, protocol: TCP }
{{- end }}
{{- end }}
