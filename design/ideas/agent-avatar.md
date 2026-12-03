# Idea: a living agent in the bridge window

**Status:** design chosen: **Kaze** (D-037, 2026-09-28), mockup `design/mockups/agent-avatar-kaze.html`. Built **after
all five phases work** (D-010 puts animations "later"): BUILD-PLAN **T-100** (moment mapping, cloud) and **T-101** (WPF,
PC), both after G5. Earlier designs are kept in `design/mockups/old-references/`.

## What the owner wants

The bridge window should show the agent as a small character with expressions, so the trader *sees* it working
next to them. Not a pet that needs care (no feeding): the closest reference is a Tamagotchi's **expressions**, not its
chores.

| Moment | Expression (examples) |
|---|---|
| Idle, no calls for a while | resting, slow blink |
| Agent is reading (bars, indicators, screenshot) | looking at the chart, eyes moving |
| Agent changes something (draws, sets a parameter) | busy: "working on it", then a small "done" |
| A plan is drafted | holding a card, waiting for the trader |
| A plan is **armed** | focused on the market, watching for the setup |
| A plan triggers / an order fills (Sim) | alert, then a short reaction to the fill |
| A request is refused (WARN / ERROR) | puzzled, with the one-line reason |
| Connection lost / plan on hold | worried, points at the amber banner |

## Notes for the design

- **Which AI:** the MCP client can say who it is (the MCP `initialize` handshake carries a client name, *inferred*).
  The character takes that AI's colour and label. Use an **original character**, not Anthropic's, Claude's or
  OpenAI's logos: those are trademarks, and this repo may go public (CLAUDE.md RULE 1 and RULE 4).
- **Driven by what already exists:** the Activity log levels (READ / AGENT / BRIDGE / WARN / ERROR), the event buffer
  (`execution`, `position.changed`, `plan.changed`) and the plan states. The avatar only *shows* state: it never acts.
- **Money safety stays visual only:** red remains reserved for ARMED (D-010); the avatar must never look like a button
  that arms or trades.
- **WPF:** vector drawing (Path geometry) with a few storyboard animations, frozen brushes (DESIGN §6); no GIFs, no
  third-party assets. Keep it cheap: no animation while the window is minimized.
- Mock it first as an HTML page (like `design/mockups/bridge-window.html`) for the owner to pick a look.
  **Done 2026-09-28:** `design/mockups/old-references/agent-avatar.html`: three original looks (A Pixel, B Bean, C Lens) in all nine
  moments, a client-colour picker, and the avatar inside the window header. The owner likes them: **kept as the basic set**,
  unchanged.
- **Concept N, "Kage" (owner, 2026-09-28):** `design/mockups/old-references/agent-avatar-ninja.html`: an original ninja, inspired by the
  word "ninja" in the platform's name, in black and orange. Annotated portrait (headband, forehead plate with a two-candle
  emblem, knot and tails that move with the mood, eye slit, mask with a mouth crease, collar, sash, belt shuriken, tabi),
  the same nine moments (meditating when idle, a chart tablet when reading, a spinning shuriken when working, a smoke puff
  when done, handing over a scroll for a drafted plan, a crouch when armed, a hop on a fill, scratching his head when
  refused, a sweat drop when worried), and the window preview. The orange follows the client colour, like the basic set.
  **Guard rails:** no NinjaTrader logo, wordmark or exact brand colours (our own orange, `#ff7a1a`), so the mascot never
  looks made or endorsed by NinjaTrader if the repo goes public (RULE 1, RULE 4); red never on him (ARMED only, D-010);
  amber only with a real warning.
- **Two ninja candidates (owner, 2026-09-28):** `design/mockups/old-references/agent-avatar-ninjas.html` puts both side by side, each with
  an annotated portrait, the nine moments and the window preview. `agent-avatar-ninja.html` keeps Kage as first drawn.
  - **N1 Kage**, with the owner's two changes: a **katana** and a **mask pulled up over the nose**. The katana is sheathed on
    his back, hilt over the left shoulder, with two cord bands in the client colour. The mask is navy, with a nose ridge and
    cheek folds, and the mouth crease is now on it.
  - **N2 Kaze** ("wind"): a new, original ninja in the chibi anime style of a picture the owner shared. Big head, spiky black
    hair with one streak in the client colour, a straight headband with the same two-candle plate, lazy half-lid eyes, the
    navy mask over the nose, a slate zip vest with coloured piping, a belt and pouch, steel forearm guards, white shin wraps
    and the same katana.
  - **Guard rails for Kaze:** he takes the *style*, not the character. No silver hair, no headband slanted over one eye, no
    green flak vest, no book, no village symbol, no special eye and no scar. If the repo goes public he must not read as a
    copy of an existing character (RULE 1, RULE 4).
  - **Both candidates:** the katana is never drawn in any moment (the agent never trades); red is never on either ninja; the
    earlier guard rails still hold.
  - **Picked: N2 Kaze (owner, 2026-09-28, D-037).** `design/mockups/agent-avatar-kaze.html` is the reference from now on.
- **Kaze, final mockup (owner, 2026-09-28):** the owner asked for two new moves.
  - **Armed:** the sword is drawn and held in both hands at the left hip, with the blade up across the body. He crouches
    and looks along the blade, and a glint runs on it.
  - **Fill:** the anime "cut after the slash". The scene jolts under a short white flash, a tapered flash cuts across a
    neutral grey price candle behind him, and a big crescent in the client colour sweeps from under his feet up to the
    blade tip, with speed lines (0 s; made bigger at the owner's request). He holds the follow-through (0.2–1.3 s),
    sheathes the sword with a click at the hilt and his eyes close (1.3 s). Then the cut line lights up, sparks fly, and
    the candle's top half slides off and falls (1.5–2.4 s). One pass is 3.2 s, played once per fill in the window. When
    still, he shows the end of the hold.
  - **All moments animated (owner, 2026-09-28):** idle floats, with rising Zz, wind wisps and a one-eye peek. Reading
    has a cursor sweeping the tablet, a ticking live bar, a new bar and a marching trend line. Working draws a zone (outline,
    fill, handles) behind the spinning shuriken. Done pops the check, with hops, a wave and sparkles. Plan drafted writes
    three lines, stamps the seal with a spreading ring and offers the scroll, while a risk/reward box for the
    short draws itself behind him: entry line, risk up in neutral grey (red is only for ARMED), reward down in green,
    then 1R / 2R. Armed breathes slowly in the stance. Refused leans and scratches under a bobbing
    "?". Worried trembles, with darting eyes, a running sweat drop, a jab at the banner and a flickering signal. The
    portrait breathes and blinks. Each moment's still frame is a complete picture of it.
  - **Colours:** the owner asked for red, then chose to keep it for ARMED. The client colours are Orange (default), Rose,
    Violet, Teal and Slate. Gold was left out because it reads as the amber of warnings.
  - **WPF:** the fill is one storyboard on opacity, a dash offset (an opacity mask for the crescent) and a few
    translates/rotates. The impact flash is one 0.3 s flash per fill; none when still or with reduced motion.

---

# Other ideas (owner, 2026-09-27)

- **Compile errors for the agent:** a read-only tool that shows NinjaScript compile errors (the editor's error list is
  not public API; check whether NinjaTrader writes them to its log).
- **Read-only strategy list:** which strategies run on which chart/account, with their parameters. Never start/stop
  (D-034).
