# Website

The static site for gatewaygovernance.ai: plain HTML, CSS and JavaScript in `public/`, with no build step and no
third-party requests. Security headers are in `public/_headers`.

```bash
npx wrangler dev       # preview at http://localhost:8787
npx wrangler deploy    # publish to gatewaygovernance.ai (needs `npx wrangler login`)
```

Control labels are the primary NIST references in `ControlCatalog`, and refusal reasons come from `GatewayReasons`.
Update the page when they change.

The stack map reads where each control lives from `data-in` on its row in `index.html`. The order of the steps is in
`map.js` and follows `StageOrder` in each gateway.
