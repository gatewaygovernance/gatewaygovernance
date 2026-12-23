# LLM gateway

The LLM gateway is the one path from agents to language models ([ADR-0017](../adr/0017-llm-gateway.md)). It
presents OpenAI-compatible endpoints, so any OpenAI SDK works by changing its base URL. Behind them it applies
policy, inspection, budgets, rate ceilings and audit, then routes to the bound provider. The reference is
[`openapi/llm-gateway.json`](openapi/llm-gateway.json).

| Endpoint | Purpose |
|---|---|
| `POST /v1/chat/completions` | Chat completion in the OpenAI wire format, streaming (`"stream": true`) or not |
| `POST /v1/embeddings` | Embeddings in the OpenAI wire format |
| `GET /v1/models` | The catalog models the calling agent may use |

## Authenticating

Use one of two credentials. Both are agent credentials; a person's token is never accepted on its own.

- **Workload identity (preferred):** a token for `api://llm-gateway` with the `Llm.Invoke` role.
- **Virtual key:** an `mcpk_` key issued by the registry for one agent and environment, in
  `Authorization: Bearer mcpk_...`. Keys are hashed at rest, checked on each call (cached for at most a minute) and
  revoked through the registry.

When the agent acts for a person, it passes that person's token in `X-Subject-Token`. The person's persona and
assurance level decide which models and data classes are allowed.

```python
from openai import OpenAI

client = OpenAI(base_url="https://llm-gateway.example/v1", api_key=workload_token,
                default_headers={"X-Subject-Token": person_token})
reply = client.chat.completions.create(model="chat-large", messages=[{"role": "user", "content": "Summarize claim C-1"}])
```

## Models and routing

- **Models.** `model` is a catalog key from the registry (e.g. `chat-large`), optionally pinned to a version. The
  gateway routes it to a provider binding in `providers.yaml`. A failover binding serves the same model and version,
  never a different model.
- **Provider credentials.** Bindings hold the provider credential, either a mounted key or the gateway's own Entra
  token for Azure OpenAI (`credential.scope`). Agents never see it, and their own credentials are never forwarded.

## Limits and inspection

- **Budgets:** each agent has a monthly token and cost budget, kept in PostgreSQL with a usage ledger. When a budget
  is used up, calls answer 429 with reason `budget_exhausted`.
- **Rate ceilings:** requests and tokens per minute, per agent and per person.
- **Inspection:** prompts are inspected before they reach the provider. Completions are inspected in windows while
  they stream, so a blocked span never reaches the client. Content safety follows the risk tier and persona
  ([ADR-0019](../adr/0019-content-safety.md)).
- **Audit:** every call writes a content-free `llm.request` event with tokens, cost, model and decision.

Errors use the [error contract](error-contract.md), wrapped in the OpenAI error shape
(`{"error": {"type", "code", "message"}}`), so SDK error handling works unchanged.

## Admin plane

`/admin/v1/...` answers only on port 8081. It needs a token for `api://llm-gateway-admin` with the `LlmGateway.Admin`
role and MFA. It reports the effective controls and the loaded bindings.
