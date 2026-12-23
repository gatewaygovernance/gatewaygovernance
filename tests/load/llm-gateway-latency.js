// k6 latency gate for LG-N01: the LLM gateway adds at most 50 ms at p99 per call, excluding model and guardrail time.
// Runs against tools/LlmGateway.LoadHarness (instant model provider), so measured latency is gateway overhead, with
// prompt and completion inspection in library mode included, plus loopback.
//
//   docker run --rm -i -e GATEWAY_URL=http://host.docker.internal:5199 grafana/k6 run - < tests/load/llm-gateway-latency.js
import http from 'k6/http';
import { check } from 'k6';

const BASE = __ENV.GATEWAY_URL || 'http://localhost:5199';
const RATE = Number(__ENV.RATE || 300);
const DURATION = __ENV.DURATION || '60s';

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

/** Obtains a workload token from the harness. */
export function setup() {
  return { token: http.get(`${BASE}/harness/tokens`).json('actor') };
}

/** One chat completion. */
export default function (data) {
  const body = JSON.stringify({
    model: 'chat-large',
    messages: [
      { role: 'system', content: 'You summarise claims.' },
      { role: 'user', content: `Summarise claim C${__ITER % 1000}.` },
    ],
    max_tokens: 64,
  });
  const response = http.post(`${BASE}/v1/chat/completions`, body, {
    headers: { Authorization: `Bearer ${data.token}`, 'Content-Type': 'application/json' },
    tags: { kind: 'call' },
  });
  check(response, { 'status 200': (r) => r.status === 200 }, { kind: 'call' });
}
