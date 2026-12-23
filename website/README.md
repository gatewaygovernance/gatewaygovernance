# Website

The static site for gatewaygovernance.ai: plain HTML, CSS and JavaScript in `public/`, with no build step and no
third-party requests. Security headers are in `public/_headers`.

```bash
npx wrangler dev       # preview at http://localhost:8787
npx wrangler deploy    # publish to gatewaygovernance.ai (needs `npx wrangler login`)
```

Control names, IDs and refusal reasons on the page come from the code (`GatewayControls`, `LlmControls`,
`RegistryControls`, `GatewayReasons`). Update the page when they change.
