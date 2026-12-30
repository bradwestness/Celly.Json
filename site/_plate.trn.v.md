# site

Pure-Terrane static site generator for **`celly-json.westness.cc`**, powered by
**Slipform** + **Tarmac** (`views/*.trn.{html,xml}`). Renders `index.html`, `sitemap.xml`,
and `terrane.boot.mjs` (`ext/browser/bridge::boot_module_js()`), verifies internal links and
`#anchor` fragments at build time via `ext/slipform/site_index::ssg_check_links`, copies static
assets (`styles.css`, `robots.txt`, `og-image.png`) into `<out_dir>`, and supports zero-Node
live-reload local preview (`--serve [--port <N>]`) via `ext/slipform/serve::slipform_serve`.

## Permissions
- Only: `alloc, async, clock, fs, io, net, rng, dom`

## Dependencies
- `std` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/slipform` (allow: `alloc, async, clock, fs, io, net, rng`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main`

## Limits
- Wasm size: <= 768 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked
