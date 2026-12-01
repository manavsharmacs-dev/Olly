using System;
using System.Collections.Generic;

namespace OllyCore
{
    /// <summary>All of Olly's settings. Saved as JSON (in %APPDATA%\Olly\settings.json on Windows).</summary>
    public sealed class OllySettings
    {
        public const double MinSize = 1.5, MaxSize = 4.0;

        /// <summary>Screen points per sprite pixel (1.5 = tiny, 4 = big).</summary>
        public double Size = 2.0;
        /// <summary>0 = calm and steady, 1 = very swingy.</summary>
        public double Swing = 0.2;
        /// <summary>How often he does things on his own (0.3 = lazy, 2 = hyper).</summary>
        public double Activity = 1.0;
        /// <summary>0 = quiet, 1 = sometimes, 2 = chatty. (Chat replies always show.)</summary>
        public int Chattiness = 1;
        /// <summary>0 = never, 1 = rarely, 2 = sometimes, 3 = often.</summary>
        public int PoopFrequency = 2;
        public bool AutoGrab = true;
        public bool ClickToDrop = true;
        /// <summary>true = above all windows; false = behind windows, on the desktop.</summary>
        public bool AlwaysOnTop = true;
        /// <summary>Grab onto desktop icons (reads icon positions from Explorer).</summary>
        public bool GrabDesktopIcons = true;
        /// <summary>30 fps instead of 60 fps, for older laptops / battery.</summary>
        public bool BatterySaver = false;
        public bool ShowGrabSpots = false;
        /// <summary>Set after the first-run welcome tip has been shown.</summary>
        public bool Welcomed = false;

        public string ApiKey = "";
        public string ApiBase = "https://api.deepseek.com";
        public string ApiModel = "deepseek-chat";

        public Vec? RopeA;
        public Vec? RopeB;
        public List<Spot> Spots = new List<Spot>();

        /// <summary>Keeps every value inside its valid range (protects against a hand-edited file).</summary>
        public void Sanitize()
        {
            Size = MathUtil.Clamp(double.IsNaN(Size) ? 2.0 : Size, MinSize, MaxSize);
            Swing = MathUtil.Clamp(double.IsNaN(Swing) ? 0.2 : Swing, 0, 1);
            Activity = MathUtil.Clamp(double.IsNaN(Activity) ? 1.0 : Activity, 0.3, 2.0);
            Chattiness = MathUtil.Clamp(Chattiness, 0, 2);
            PoopFrequency = MathUtil.Clamp(PoopFrequency, 0, 3);
            if (string.IsNullOrWhiteSpace(ApiBase)) ApiBase = "https://api.deepseek.com";
            if (string.IsNullOrWhiteSpace(ApiModel)) ApiModel = "deepseek-chat";
            ApiKey = (ApiKey ?? "").Trim();
            if (Spots == null) Spots = new List<Spot>();
        }

        public string ToJson()
        {
            var spots = new List<object>();
            foreach (Spot s in Spots) spots.Add(new List<object> { s.A.X, s.A.Y, s.B.X, s.B.Y });
            var d = new Dictionary<string, object>
            {
                ["size"] = Size,
                ["swing"] = Swing,
                ["activity"] = Activity,
                ["chattiness"] = Chattiness,
                ["poopFrequency"] = PoopFrequency,
                ["autoGrab"] = AutoGrab,
                ["clickToDrop"] = ClickToDrop,
                ["alwaysOnTop"] = AlwaysOnTop,
                ["grabDesktopIcons"] = GrabDesktopIcons,
                ["batterySaver"] = BatterySaver,
                ["showGrabSpots"] = ShowGrabSpots,
                ["welcomed"] = Welcomed,
                ["apiKey"] = ApiKey,
                ["apiBase"] = ApiBase,
                ["apiModel"] = ApiModel,
                ["rope"] = RopeA.HasValue && RopeB.HasValue
                    ? new List<object> { RopeA.Value.X, RopeA.Value.Y, RopeB.Value.X, RopeB.Value.Y }
                    : null,
                ["spots"] = spots,
            };
            return Json.Serialize(d);
        }

        /// <summary>Reads settings; anything missing or malformed falls back to defaults.</summary>
        public static OllySettings FromJson(string json)
        {
            var s = new OllySettings();
            var d = Json.Obj(Json.TryParse(json ?? ""));
            if (d == null) return s;

            s.Size = Json.Num(Json.Get(d, "size")) ?? s.Size;
            s.Swing = Json.Num(Json.Get(d, "swing")) ?? s.Swing;
            s.Activity = Json.Num(Json.Get(d, "activity")) ?? s.Activity;
            s.Chattiness = (int)(Json.Num(Json.Get(d, "chattiness")) ?? s.Chattiness);
            s.PoopFrequency = (int)(Json.Num(Json.Get(d, "poopFrequency")) ?? s.PoopFrequency);
            s.AutoGrab = Json.Bool(Json.Get(d, "autoGrab")) ?? s.AutoGrab;
            s.ClickToDrop = Json.Bool(Json.Get(d, "clickToDrop")) ?? s.ClickToDrop;
            s.AlwaysOnTop = Json.Bool(Json.Get(d, "alwaysOnTop")) ?? s.AlwaysOnTop;
            s.GrabDesktopIcons = Json.Bool(Json.Get(d, "grabDesktopIcons")) ?? s.GrabDesktopIcons;
            s.BatterySaver = Json.Bool(Json.Get(d, "batterySaver")) ?? s.BatterySaver;
            s.ShowGrabSpots = Json.Bool(Json.Get(d, "showGrabSpots")) ?? s.ShowGrabSpots;
            s.Welcomed = Json.Bool(Json.Get(d, "welcomed")) ?? s.Welcomed;
            s.ApiKey = Json.Str(Json.Get(d, "apiKey")) ?? s.ApiKey;
            s.ApiBase = Json.Str(Json.Get(d, "apiBase")) ?? s.ApiBase;
            s.ApiModel = Json.Str(Json.Get(d, "apiModel")) ?? s.ApiModel;

            var rope = ReadNumbers(Json.Get(d, "rope"));
            if (rope != null && rope.Length == 4)
            {
                s.RopeA = new Vec(rope[0], rope[1]);
                s.RopeB = new Vec(rope[2], rope[3]);
            }
            var spots = Json.Arr(Json.Get(d, "spots"));
            if (spots != null)
            {
                foreach (object o in spots)
                {
                    var v = ReadNumbers(o);
                    if (v != null && v.Length == 4) s.Spots.Add(new Spot(new Vec(v[0], v[1]), new Vec(v[2], v[3])));
                }
            }
            s.Sanitize();
            return s;
        }

        private static double[] ReadNumbers(object o)
        {
            var a = Json.Arr(o);
            if (a == null) return null;
            var result = new double[a.Count];
            for (int i = 0; i < a.Count; i++)
            {
                double? n = Json.Num(a[i]);
                if (n == null || double.IsNaN(n.Value) || double.IsInfinity(n.Value)) return null;
                result[i] = n.Value;
            }
            return result;
        }
    }
}
