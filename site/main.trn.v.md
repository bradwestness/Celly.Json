# site/main

Pure-Terrane static site builder CLI for `celly-json.westness.cc`.
Renders `index.html` and `sitemap.xml` from compile-time verified Tarmac templates
(`site/views/*.trn.{html,xml}`), emits `terrane.boot.mjs` from
`ext/browser/bridge::boot_module_js()`, and copies static assets (`styles.css`,
`robots.txt`, `og-image.png`) into the target output directory.

## Permissions
- Only: `alloc, io, fs`

## Dependencies
- `std` (allow: `alloc, io, fs`)
- `ext/browser` (allow: `alloc`)

## Limits
- Wasm size: <= 512 KB
- Memory: <= 16 MB
- Fuel: <= 200,000,000
- Overflow: checked

## Behavior

### `main(args: string) -> int`

Runs the static site build targeting relative output directory `args` (defaulting to
`"site-dist"` when empty). Returns `0` on success or `1` on error.

- Returns `result == 0 or result == 1`
