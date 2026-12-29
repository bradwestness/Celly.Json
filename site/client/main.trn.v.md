# site_client/main

Browser WebAssembly controller for `celly-json.westness.cc` (`Only: alloc, dom`),
replacing the inline theme-toggle script with a Z3-verified `.wasm` module mounted by
`terrane.boot.mjs`.

## Permissions
- Only: `alloc, dom`

## Dependencies
- `std/core` (allow: `pure`)
- `ext/browser` (allow: `alloc, dom`)

## Limits
- Wasm size: <= 64 KB
- Memory: <= 2 MB
- Fuel: <= 2,000,000
- Overflow: checked

## Behavior

### `toggle_theme_name(current: bytes) -> bytes`

Toggles `"dark"` to `"light"` and any other theme value to `"dark"`.

- Returns `len(result) >= 4`

| current | returns |
| --- | --- |
| "dark" | "light" |
| "light" | "dark" |
| "" | "dark" |

### `mount() -> unit`

Wires `#theme-toggle` against `<html data-theme>` and `localStorage` key `"theme"` with
live OS `prefers-color-scheme` tracking (`follow_system = true`).

- Unchecked: `browser theme toggle DOM/matchMedia/localStorage host FFI`
