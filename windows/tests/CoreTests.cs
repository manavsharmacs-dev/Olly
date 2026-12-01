using System;
using System.Collections.Generic;
using OllyCore;

namespace OllyTests
{
    public static class JsonTests
    {
        [Test]
        public static void ParsesNestedStructures()
        {
            var o = Json.Obj(Json.Parse("{\"a\": [1, 2.5, -3e2, true, false, null], \"b\": {\"c\": \"hi\"}}"));
            var a = Json.Arr(o["a"]);
            Assert.Equal(6, a.Count);
            Assert.Equal(1.0, (double)a[0]);
            Assert.Equal(2.5, (double)a[1]);
            Assert.Equal(-300.0, (double)a[2]);
            Assert.Equal(true, (bool)a[3]);
            Assert.Equal(false, (bool)a[4]);
            Assert.True(a[5] == null);
            Assert.Equal("hi", Json.Str(Json.Path(o, "b", "c")));
        }

        [Test]
        public static void DecodesEscapesAndEmoji()
        {
            string s = Json.Str(Json.Parse("\"line\\nbreak \\\"q\\\" \\\\ \\u00e9 \\ud83d\\udca9\""));
            Assert.Equal("line\nbreak \"q\" \\ é 💩", s);
        }

        [Test]
        public static void RoundTripsThroughSerialize()
        {
            var original = new Dictionary<string, object>
            {
                ["text"] = "Ook! \"quoted\" \n tab\t 💩 é",
                ["n"] = 3.25,
                ["i"] = 42,
                ["list"] = new List<object> { 1, "two", null, false },
                ["nested"] = new Dictionary<string, object> { ["x"] = -0.5 },
            };
            var back = Json.Obj(Json.Parse(Json.Serialize(original)));
            Assert.Equal("Ook! \"quoted\" \n tab\t 💩 é", Json.Str(back["text"]));
            Assert.Equal(3.25, Json.Num(back["n"]).Value);
            Assert.Equal(42.0, Json.Num(back["i"]).Value);
            Assert.Equal(4, Json.Arr(back["list"]).Count);
            Assert.Equal(-0.5, Json.Num(Json.Path(back, "nested", "x")).Value);
        }

        [Test]
        public static void SerializesNumbersInvariantly()
        {
            var prev = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                Assert.Equal("[1.5,2,-0.25]", Json.Serialize(new List<object> { 1.5, 2.0, -0.25 }));
                Assert.Equal(1.5, Json.Num(Json.Arr(Json.Parse("[1.5]"))[0]).Value);
            }
            finally
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = prev;
            }
        }

        [Test]
        public static void RejectsBrokenJson()
        {
            Assert.Throws<FormatException>(() => Json.Parse("{\"a\": }"));
            Assert.Throws<FormatException>(() => Json.Parse("[1, 2"));
            Assert.Throws<FormatException>(() => Json.Parse("{} extra"));
            Assert.Throws<FormatException>(() => Json.Parse("\"unterminated"));
            Assert.True(Json.TryParse("nope") == null);
            Assert.True(Json.TryParse("") == null);
        }

        [Test]
        public static void PathHandlesMissingPieces()
        {
            var o = Json.Parse("{\"choices\": []}");
            Assert.True(Json.Path(o, "choices", 0, "message") == null);
            Assert.True(Json.Path(null, "x") == null);
            Assert.True(Json.Path(o, "missing", "x") == null);
        }
    }

    public static class SettingsTests
    {
        [Test]
        public static void RoundTripsEverything()
        {
            var s = new OllySettings
            {
                Size = 3.1, Swing = 0.7, Activity = 1.6, Chattiness = 2, PoopFrequency = 3,
                AutoGrab = false, ClickToDrop = false, AlwaysOnTop = false, GrabDesktopIcons = false,
                BatterySaver = true, ShowGrabSpots = true, Welcomed = true,
                ApiKey = "sk-test", ApiBase = "https://example.com/v1", ApiModel = "m",
                RopeA = new Vec(10, 800), RopeB = new Vec(900, 790),
            };
            s.Spots.Add(new Spot(new Vec(5, 6), new Vec(5, 6)));
            s.Spots.Add(new Spot(new Vec(100, 200), new Vec(300, 250)));
            var b = OllySettings.FromJson(s.ToJson());
            Assert.Equal(3.1, b.Size);
            Assert.Equal(0.7, b.Swing);
            Assert.Equal(1.6, b.Activity);
            Assert.Equal(2, b.Chattiness);
            Assert.Equal(3, b.PoopFrequency);
            Assert.False(b.AutoGrab);
            Assert.False(b.ClickToDrop);
            Assert.False(b.AlwaysOnTop);
            Assert.False(b.GrabDesktopIcons);
            Assert.True(b.BatterySaver);
            Assert.True(b.ShowGrabSpots);
            Assert.True(b.Welcomed);
            Assert.Equal("sk-test", b.ApiKey);
            Assert.Equal("https://example.com/v1", b.ApiBase);
            Assert.Equal("m", b.ApiModel);
            Assert.Equal(new Vec(10, 800), b.RopeA.Value);
            Assert.Equal(new Vec(900, 790), b.RopeB.Value);
            Assert.Equal(2, b.Spots.Count);
            Assert.Equal(new Vec(300, 250), b.Spots[1].B);
        }

        [Test]
        public static void GarbageFallsBackToDefaults()
        {
            foreach (string bad in new[] { "", "null", "[]", "{nope", "{\"size\": \"huge\", \"rope\": [1,2]}" })
            {
                var s = OllySettings.FromJson(bad);
                Assert.Equal(2.0, s.Size, bad);
                Assert.True(s.RopeA == null, bad);
                Assert.True(s.AlwaysOnTop, bad);
            }
            Assert.True(OllySettings.FromJson(null) != null);
        }

        [Test]
        public static void OutOfRangeValuesAreClamped()
        {
            var s = OllySettings.FromJson("{\"size\": 99, \"swing\": -4, \"activity\": 0, \"chattiness\": 7, \"poopFrequency\": -2, \"apiBase\": \"  \"}");
            Assert.Equal(OllySettings.MaxSize, s.Size);
            Assert.Equal(0.0, s.Swing);
            Assert.Equal(0.3, s.Activity);
            Assert.Equal(2, s.Chattiness);
            Assert.Equal(0, s.PoopFrequency);
            Assert.Equal("https://api.deepseek.com", s.ApiBase);
        }
    }

    public static class WorldTests
    {
        public static World MakeWorld()
        {
            var w = new World();
            w.SetScreen(new RectD(0, 0, 1440, 900), 70);
            w.SetRope(new Vec(1100, 800), new Vec(300, 800));   // reversed on purpose
            return w;
        }

        [Test]
        public static void RopeIsOrderedAndSags()
        {
            var w = MakeWorld();
            Assert.Equal(300.0, w.RopeA.Value.X);
            Assert.Equal(1100.0, w.RopeB.Value.X);
            Assert.Equal(33, w.RopePoints.Count);
            Assert.Equal(new Vec(300, 800), w.RopePoints[0]);
            Assert.Equal(new Vec(1100, 800), w.RopePoints[32]);
            Assert.True(w.RopePoint(700, out Vec mid, out bool atEnd));
            Assert.False(atEnd);
            Assert.Near(800 - 45, mid.Y, 0.01, "max sag is 45pt for an 800pt rope");
        }

        [Test]
        public static void RopePointClampsAtEnds()
        {
            var w = MakeWorld();
            Assert.True(w.RopePoint(50, out Vec p, out bool atEnd));
            Assert.True(atEnd);
            Assert.Equal(new Vec(300, 800), p);
            Assert.True(w.RopePoint(5000, out p, out atEnd));
            Assert.True(atEnd);
            Assert.Equal(new Vec(1100, 800), p);
            var empty = new World();
            Assert.False(empty.RopePoint(10, out p, out atEnd));
        }

        [Test]
        public static void NearestGrabFindsTheRope()
        {
            var w = MakeWorld();
            w.RopePoint(500, out Vec onRope, out _);
            var hit = w.NearestGrab(onRope + new Vec(0, -20), 30);
            Assert.True(hit.HasValue);
            Assert.Equal("rope", hit.Value.SolidId);
            Assert.Near(0, hit.Value.Point.DistanceTo(onRope), 25);
            Assert.False(w.NearestGrab(new Vec(500, 300), 30).HasValue);
        }

        [Test]
        public static void SpotsAddAndRemove()
        {
            var w = MakeWorld();
            w.AddSpot(new Vec(200, 400), new Vec(200, 400));        // peg
            w.AddSpot(new Vec(600, 300), new Vec(800, 350));        // branch
            Assert.Equal(2, w.Spots.Count);
            var hit = w.NearestGrab(new Vec(205, 395), 20);
            Assert.True(hit.HasValue);
            Assert.Equal(SolidKind.Spot, hit.Value.Kind);
            Assert.True(w.Resolve(hit.Value.SolidId, hit.Value.Offset).HasValue);
            Assert.True(w.RemoveSpot(new Vec(700, 330)));
            Assert.Equal(1, w.Spots.Count);
            Assert.False(w.RemoveSpot(new Vec(1000, 100)));
            w.ClearSpots();
            Assert.Equal(0, w.Spots.Count);
            Assert.False(w.NearestGrab(new Vec(205, 395), 20).HasValue);
        }

        [Test]
        public static void IconsFollowTheirOrigin()
        {
            var w = MakeWorld();
            w.SetIcons(new[] { new DesktopIcon { Id = "a", Bounds = new RectD(100, 500, 60, 60) } });
            var hit = w.NearestGrab(new Vec(130, 565), 10);
            Assert.True(hit.HasValue);
            Assert.Equal("icon:a", hit.Value.SolidId);
            Assert.Equal(SolidKind.Icon, w.KindOf("icon:a").Value);
            // Icon moves 50pt right: the same grip moves with it.
            w.SetIcons(new[] { new DesktopIcon { Id = "a", Bounds = new RectD(150, 500, 60, 60) } });
            Vec moved = w.Resolve("icon:a", hit.Value.Offset).Value;
            Assert.Near(hit.Value.Point.X + 50, moved.X, 0.001);
            // Icon removed: grip no longer resolves.
            w.SetIcons(new DesktopIcon[0]);
            Assert.True(w.Resolve("icon:a", hit.Value.Offset) == null);
            Assert.True(w.Solids.ContainsKey("rope"), "rope must survive icon updates");
        }
    }

    public static class SpriteTests
    {
        private static Vec[] RestTips()
        {
            var tips = new Vec[4];
            foreach (Limb l in LimbInfo.All) tips[(int)l] = LimbInfo.JointPx(l) + new Vec(0, -8);
            return tips;
        }

        [Test]
        public static void RendersAFullCanvasWithOutline()
        {
            uint[] px = OllySprite.Render(RestTips(), new SpriteFace { Mouth = Mouth.Smile });
            Assert.Equal(64 * 64, px.Length);
            int outline = 0, opaque = 0;
            foreach (uint p in px)
            {
                if (p == OllySprite.Outline) outline++;
                if (p != 0) { opaque++; Assert.Equal(0xFFu, p >> 24, "pixels are fully opaque or transparent"); }
            }
            Assert.True(outline > 50, "has an outline");
            Assert.True(opaque > 500 && opaque < 3000, "reasonable body size: " + opaque);
            Assert.Equal(0u, px[0], "corner is transparent");
        }

        [Test]
        public static void FaceStatesDiffer()
        {
            uint[] a = OllySprite.Render(RestTips(), new SpriteFace { Mouth = Mouth.Smile });
            uint[] b = OllySprite.Render(RestTips(), new SpriteFace { Mouth = Mouth.Oh });
            uint[] c = OllySprite.Render(RestTips(), new SpriteFace { Mouth = Mouth.Smile, Blink = true });
            uint[] d = OllySprite.Render(RestTips(), new SpriteFace { Mouth = Mouth.Smile });
            Assert.False(Same(a, b), "mouth changes the sprite");
            Assert.False(Same(a, c), "blink changes the sprite");
            Assert.True(Same(a, d), "rendering is deterministic");
        }

        [Test]
        public static void ExtremeLimbPositionsStayInBounds()
        {
            var tips = new[] { new Vec(-500, 500), new Vec(500, -500), new Vec(double.MaxValue / 1e300, 0), new Vec(0, -60) };
            uint[] px = OllySprite.Render(tips, new SpriteFace { LookDX = 7 });   // LookDX out of range too
            Assert.Equal(64 * 64, px.Length);
        }

        [Test]
        public static void PoopArtHasExpectedSize()
        {
            uint[] ball = PoopSprite.Ball(out int w, out int h);
            Assert.Equal(10, w);
            Assert.Equal(10, h);
            Assert.Equal(100, ball.Length);
            PoopSprite.Splat(out w, out h);
            Assert.Equal(13, w);
            Assert.Equal(7, h);
        }

        private static bool Same(uint[] a, uint[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
