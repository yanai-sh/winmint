# WinMint Bootstrap Worker

The Worker serves the maintainer toolkit bootstrap and its CLI, validation, and Gate B wrappers. Routes live in [src/index.js](src/index.js). [wrangler.jsonc](wrangler.jsonc) owns the custom domain and upstream script ref.

From this directory, deploy with `bunx wrangler@latest deploy --config wrangler.jsonc`. Verify the response without executing it.

```powershell
(Invoke-WebRequest https://winmint.yanai.sh/).StatusCode
(Invoke-WebRequest https://winmint.yanai.sh/validate).StatusCode
```
