# Use cases — in the owner's words (paraphrased), 2026-09-26

These are the scenarios that define "done". Design the tool catalog against them.

## Operate the software (no orders)

1. **Draw the zones for me.** "Draw the horizontal support/resistance areas you see on my 5-minute chart."
   The agent reads the 5m bars, proposes zones, and draws them as tagged rectangles on *that* chart.
   Follow-ups: "move the top one up two ticks", "delete the zones you drew yesterday", "make them grey".
2. **Read the picture.** Analyse the 1m, 2m and 5m together — structure, where price sits against the
   trend cloud, where the day's levels are. Read what is **on the chart**, never re-derive a value that
   could disagree with what the trader sees.
3. **Change settings by talking.** "Set the EMA on the 1-minute to 21." "Switch this chart to 2 minutes."
   "Turn the volume panel off."
4. **Platform settings.** Tools > Options, Hot Keys. "Bind Ctrl+H to horizontal line." These are persistent
   (stored in NinjaTrader's own files) → queued, approved per change, applied at the next start.
5. **Answer questions about my state.** "What's my open risk?" "What orders are working?" "Where is my stop?"

## Plans the trader arms (orders — last phase, Sim first)

6. **"Watch it while I make a sandwich."** The trader is waiting for a trend to break. "If a 1-minute
   candle closes below the trend and the break is confirmed, short with my normal risk; stop at the high
   of the last candle inside the trend." The agent drafts; the trader arms in NinjaTrader and leaves.
7. **Stop from a candle that does not exist yet.** The trend holds; price pushes into it, fails, and the
   trend keeps its colour. Enter after the first candle of the structure that formed before the fight;
   stop at the extreme of the candle that fought the trend hardest. Works long and short. The stop *rule*
   is known at arm time; the stop *price* only at trigger time.
8. **Scale in / scale out.** A plan attached to an open position: "if it pulls back to the zone and
   holds, add one with the same stop"; "take one off at 1R". Fires only if the position is still what the
   plan expects.

## Non-goals

- The agent does not decide to trade. No strategy invents entries.
- Not built for execution speed. An LLM round trip takes seconds; triggers run in C# on bar close.
- No notification noise while trading. Silent unless something fails.
