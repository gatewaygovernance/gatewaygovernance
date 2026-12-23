// k6 latency gate for MG-N01: the gateway adds at most 50 ms at p99 per call, excluding inspection.
// Runs against tools/Gateway.LoadHarness (instant backend), so measured latency is gateway overhead plus loopback.
//
//   docker run --rm -i -e GATEWAY_URL=http://host.docker.internal:5099 grafana/k6 run - < tests/load/gateway-latency.js
// PROTOCOL=stateless measures the MCP 2026-07-28 path (no session; per-request _meta and mirrored headers).
import http from 'k6/http';
import { check, fail } from 'k6';

const BASE = __ENV.GATEWAY_URL || 'http://localhost:5099';
// Tools to rotate through (fan-out across servers when they live on different servers), with their argument names.
const TOOLS = (__ENV.TOOLS || 'claims_lookup').split(',');
const ARGUMENTS = { claims_lookup: 'claimId', formulary_search: 'ndc', member_contact: 'memberId' };
const RATE = Number(__ENV.RATE || 300);
const DURATION = __ENV.DURATION || '60s';
const STATELESS = (__ENV.PROTOCOL || 'session') === 'stateless';
// Arguments mirrored into Mcp-Param-* headers on the stateless revision (x-mcp-header in the test catalog).
const PARAM_HEADERS = { claims_lookup: 'ClaimId' };

export const options = {
  scenarios: {
    steady: {
      executor: 'constant-arrival-rate',
      rate: RATE,
      timeUnit: '1s',
      duration: DURATION,
      preAllocatedVUs: 60,
      maxVUs: 200,
    },
  },
  thresholds: {
    'http_req_duration{kind:call}': ['p(99)<50'],
    'checks{kind:call}': ['rate>0.999'],
  },
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

/** Obtains tokens from the harness and, for the session revision, performs the MCP initialize handshake once. */
export function setup() {
  const tokens = http.get(`${BASE}/harness/tokens`).json();
  if (STATELESS) return { tokens };
  const headers = baseHeaders(tokens);
  const init = http.post(`${BASE}/mcp`, JSON.stringify({
    jsonrpc: '2.0', id: 1, method: 'initialize',
    params: { protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'k6', version: '1' } },
  }), { headers });
  if (init.status !== 200) fail(`initialize failed: ${init.status} ${init.body}`);

  const session = init.headers['Mcp-Session-Id'];
  const version = init.json('result.protocolVersion');
  http.post(`${BASE}/mcp`, JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }),
    { headers: Object.assign({}, headers, { 'Mcp-Session-Id': session, 'MCP-Protocol-Version': version }) });
  return { tokens, session, version };
}

/** One authorized tools/call through the full pipeline. */
export default function (data) {
  const tool = TOOLS[__ITER % TOOLS.length];
  const params = { name: tool, arguments: { [ARGUMENTS[tool]]: 'C12345678' } };
  let headers;
  if (STATELESS) {
    params._meta = {
      'io.modelcontextprotocol/protocolVersion': '2026-07-28',
      'io.modelcontextprotocol/clientCapabilities': {},
    };
    headers = Object.assign(baseHeaders(data.tokens), { 'MCP-Protocol-Version': '2026-07-28', 'Mcp-Method': 'tools/call', 'Mcp-Name': tool });
    if (PARAM_HEADERS[tool]) headers[`Mcp-Param-${PARAM_HEADERS[tool]}`] = 'C12345678';
  } else {
    headers = Object.assign(baseHeaders(data.tokens), { 'Mcp-Session-Id': data.session, 'MCP-Protocol-Version': data.version });
  }
  const response = http.post(`${BASE}/mcp`, JSON.stringify({
    jsonrpc: '2.0', id: __ITER + 2, method: 'tools/call', params,
  }), { headers, tags: { kind: 'call' } });
  check(response, { 'status 200': (r) => r.status === 200, 'has result': (r) => r.body.includes('"result"') }, { kind: 'call' });
}

/** Headers carrying the dual token. */
function baseHeaders(tokens) {
  return {
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
    Authorization: `Bearer ${tokens.actor}`,
    'X-Subject-Token': tokens.subject,
  };
}
