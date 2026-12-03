using System;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/instruments/{fullName} (API.md §5.2). The router has already URL-decoded the name ("MNQ%2012-26" →
    /// "MNQ 12-26"). lastPrice is NinjaTrader's last trade for the instrument, or null when it has none (no data
    /// subscription yet; inferred).
    /// </summary>
    internal sealed class InstrumentHandler
    {
        public JsonValue Handle(HttpRequest req)
        {
            var name = req.PathParams["fullName"];
            // create: false, so a mistyped name never creates an instrument in NinjaTrader's database.
            global::NinjaTrader.Cbi.Instrument instrument = null;
            if (!string.IsNullOrWhiteSpace(name))
            {
                try { instrument = global::NinjaTrader.Cbi.Instrument.GetInstrument(name, false); }
                catch (Exception ex) { BridgeLog.Info("GetInstrument threw " + ex.GetType().Name + "; treated as not found"); }   // PROBES §P7
            }
            if (instrument == null)
                throw new BridgeException(ErrorCode.InstrumentNotFound, "No instrument named '" + name + "'.",
                    JsonValue.NewObject().Add("instrument", JsonValue.String(name)));

            var master = instrument.MasterInstrument;
            var info = new InstrumentInfo
            {
                FullName = instrument.FullName,
                MasterName = master.Name,
                TickSize = master.TickSize,
                PointValue = master.PointValue,
                Currency = AccountsHandler.Iso(master.Currency),
                TradingHours = master.TradingHours != null ? master.TradingHours.Name : null,
            };

            // MarketData.Last's Time is inferred to be in the display time zone, like bar times.
            var md = instrument.MarketData;
            var last = md != null ? md.Last : null;
            if (last != null && last.Time != default(System.DateTime))   // no tick yet: inferred default time
            {
                info.LastPrice = master.RoundToTickSize(last.Price);
                info.LastPriceTime = ChartsHandler.BarTime(last.Time, BridgeHost.DisplayTimeZone);
            }
            return info.ToJson();
        }
    }
}
