# site_client

Pure-Terrane, Z3-verified browser WebAssembly controller (`Only: alloc, dom`) powering
client-side interactivity on **`celly-json.westness.cc`**: light/dark theme toggle
(`#theme-toggle` with `matchMedia` OS tracking and `localStorage` persistence).

Compiled directly to `wasm/site.wasm` and loaded via `ext/browser/bridge::boot_module_js()`
(`terrane.boot.mjs`) with zero hand-written UI JavaScript.

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main::mount`

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 2,000,000
- Overflow: checked
