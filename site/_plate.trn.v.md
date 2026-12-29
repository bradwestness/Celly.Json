# site

Pure-Terrane static site generator for **`celly-json.westness.cc`**, powered by
**Slipform** + **Tarmac** (`views/*.trn.{html,xml}`). Renders `index.html`, `sitemap.xml`,
and `terrane.boot.mjs` (`ext/browser/bridge::boot_module_js()`) and copies static assets
(`styles.css`, `robots.txt`, `og-image.png`) into `<out_dir>`.

## Permissions
- Only: `alloc, io, fs, dom`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc, dom`)

## Entrypoint
- `main`

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked
