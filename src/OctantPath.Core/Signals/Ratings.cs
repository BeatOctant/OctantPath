using System;
using System.Collections.Generic;
using OctantPath.Core.Maps;

namespace OctantPath.Core.Signals
{
    // 結果画面の Good・Bad（signal の rating）。譜面ごとに最後の印が効き、押している方をもう一度押すと外れる（none）
    public static class Ratings
    {
        public const string Good = "good";
        public const string Bad = "bad";
        public const string None = "none";

        // 押したあとの印。押している方を押したら外す
        public static string AfterPress(string current, string pressed) => current == pressed ? None : pressed;

        // 譜面の最後の印（good か bad）。印がないか外したなら null
        public static string Last(IEnumerable<SignalEvent> events, string hash, string characteristic, string difficulty)
        {
            var key = SignalLog.ChartKey(hash, characteristic, difficulty);
            string last = null;
            foreach (var e in events ?? Array.Empty<SignalEvent>())
            {
                if (e.Type == SignalTypes.Rating && SignalLog.ChartKey(e) == key)
                {
                    last = e.Value;
                }
            }
            return last == Good || last == Bad ? last : null;
        }

        // どれか 1 つの譜面の最後の印が good のマップ（hash）
        public static HashSet<string> GoodMaps(IEnumerable<SignalEvent> events)
        {
            var last = new Dictionary<string, (string Hash, string Value)>();
            foreach (var e in events ?? Array.Empty<SignalEvent>())
            {
                if (e.Type == SignalTypes.Rating && e.Hash != null)
                {
                    last[SignalLog.ChartKey(e)] = (MapHash.Normalize(e.Hash), e.Value);
                }
            }
            var maps = new HashSet<string>();
            foreach (var chart in last.Values)
            {
                if (chart.Value == Good)
                {
                    maps.Add(chart.Hash);
                }
            }
            return maps;
        }
    }
}
