# UI foundation

`trade-lab-window-reference.html` — the owner's LF Trade Lab window (a NinjaTrader recorder add-on),
as the visual reference for this project's NinjaTrader window. **All data in it is fake.** Open it in a
browser; the tabs, log filter and recording toggle are clickable.

Take from it the language, not the content:
- the colour tokens in `:root` (near-black page, `--card` surfaces, 1px `--line` borders)
- Segoe UI 12px for text, Consolas for prices, ids and logs
- one red accent reserved for the single primary state (there: RECORDING; here: ARMED)
- status dots (green / amber / grey / red), uppercase small tile labels
- a tab strip with a blue underline; a log filtered Trades / Warnings / All
- every control next to the thing it acts on; amber only for real, current warnings

The shipped version is WPF (`NTWindow` + `IWorkspacePersistence`, frozen static brushes) — see
`design/DESIGN.md` §6 for why both matter.
