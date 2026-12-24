using System;
using System.Collections.Generic;
using System.Reflection;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using EFT.Weather;
using HarmonyLib;
using RenderStackStructure.PbrSkyStructure;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.Rendering;

namespace Bliss.Features.World
{
    [Order(440)]
    public sealed class AtmosphereFeature : Feature
    {
        public sealed class Tint
        {
            public bool On;
            public Color Color;
            public float Strength = 50f;
        }

        public sealed class Config
        {
            public bool TimeLock;
            public KeyCode TimeKey = KeyCode.None;
            public float Hour = 12f;
            public float TimeSpeed = 0f;

            public bool Weather;
            public KeyCode WeatherKey = KeyCode.None;
            public string Preset = "Clear";
            public bool OvClouds = true, OvRain = true, OvFog = true, OvWind, OvLightning = true;
            public float Clouds = -1f;
            public float Rain;
            public float Lightning;
            public float Fog = 0.001f;
            public float Wind = 0.5f;

            // For old profiles
            public bool Winter;
            public int Season;

            public Tint Sky = new Tint { Color = Hex.Parse("#7A5CFF") };
            public Tint CloudTint = new Tint { Color = Hex.Parse("#FFB3D9") };
            public Tint Light = new Tint { Color = Hex.Parse("#FFC27A") };
            public Tint Ambient = new Tint { Color = Hex.Parse("#6FA8FF") };
            public float SkyBrightness = 100f, SkyContrast = 100f, Stars = 100f;

            public Tint FogTint = new Tint { Color = Hex.Parse("#A66FFE") };
            public float FogDensity = 100f;

            public bool Storm;
            public KeyCode StrikeKey = KeyCode.None;
            public float StormEvery = 20f;
            public bool Bolts = true;
            public Color BoltColor = Hex.Parse("#DCE2FF");
            public float FlashStrength = 100f;
            public float Thunder = 80f;

            public Dictionary<string, JObject> Looks = new Dictionary<string, JObject>();

            public float SkyGlow = 50f;
            public bool OwnFog;
            public float OwnFogDistance = 150f;
            public float OwnFogStart = 5f;
            public float OwnFogOpacity = 85f;
            public float OwnFogGlow = 50f;

            public bool Mist;
            public Color MistColor = Hex.Parse("#C9D6FF");
            public float MistHeight = 3f, MistDensity = 100f;

            public bool StarsAlways;
            public float StarAmount = 100f;
            public bool Aurora;
            public Color AuroraColor = Hex.Parse("#3DFFB0"), AuroraTop = Hex.Parse("#9A5CFF");
            public float AuroraStrength = 100f;
            public bool Meteors;
            public float MeteorEvery = 10f;

            public Tint MoonTint = new Tint { Color = Hex.Parse("#FFD7B0") };
            public float MoonSize = 100f, MoonBrightness = 100f, MoonHalo = 100f;
            public float SunRays = 100f;

            public bool Migrated;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "atmosphere";
        public override object Settings => _cfg;
        public override string MenuCard => "World";
        public override int MenuOrder => 20;

        private static bool Allowed => GameState.InRaid && GameState.CombatAllowed;

        public override void ListActive(List<string> into)
        {
            if (_cfg.TimeLock) into.Add("time " + Clock(_cfg.Hour));
            if (_cfg.Weather && AnyOverride) into.Add("weather");

            if (_cfg.Storm) into.Add("lightning storm");
            if (AnySkyTint || SkySlidersMoved) into.Add("sky colors");
            if (_cfg.FogTint.On || _cfg.OwnFog || Mathf.Abs(_cfg.FogDensity - 100f) > 0.5f) into.Add("fog color");
            if (_cfg.Mist) into.Add("ground mist");
            if (NightSkyOn) into.Add("night sky");
        }

        private static bool AnyOverride => _cfg.OvClouds || _cfg.OvRain || _cfg.OvFog || _cfg.OvWind || _cfg.OvLightning;
        private static bool AnySkyTint => _cfg.Sky.On || _cfg.CloudTint.On || _cfg.Light.On || _cfg.Ambient.On || _cfg.MoonTint.On;
        private static bool Moved(float v) => Mathf.Abs(v - 100f) > 0.5f;
        private static bool SkySlidersMoved =>
            Moved(_cfg.SkyBrightness) || Moved(_cfg.SkyContrast) || Moved(_cfg.Stars) ||
            Moved(_cfg.MoonSize) || Moved(_cfg.MoonBrightness) || Moved(_cfg.MoonHalo);

        // Setup

        public override void Init() => Hooks.Enable(new FogPatch());

        public override void OnSettingsLoaded()
        {
            if (_cfg.Migrated) return;
            _cfg.Migrated = true;
            if (WorldToolsFeature.TakeLegacy(out bool timeLock, out KeyCode timeKey, out float hour, out bool noRain, out bool noFog, out bool clearSky))
            {
                _cfg.TimeLock = timeLock; _cfg.TimeKey = timeKey; _cfg.Hour = hour;
                if (noRain || noFog || clearSky)
                {
                    _cfg.Weather = true;
                    _cfg.Preset = "Custom";
                    _cfg.OvRain = _cfg.OvLightning = noRain; _cfg.Rain = 0f; _cfg.Lightning = 0f;
                    _cfg.OvFog = noFog; _cfg.Fog = 0f;
                    _cfg.OvClouds = clearSky; _cfg.Clouds = -1f;
                    _cfg.OvWind = false;
                }
                Log.Info("Atmosphere: time of day and weather settings moved here from World");
            }
            MenuSystem.MarkDirty();
        }

        // Frame

        private object _world;

        public override void Update()
        {
            Hotkey.Toggle(_cfg.TimeKey, ref _cfg.TimeLock, "Time of day");
            Hotkey.Toggle(_cfg.WeatherKey, ref _cfg.Weather, "Weather");

            if (!ReferenceEquals(GameState.World, _world)) { ResetRaid(); _world = GameState.World; }
            if (Hotkey.Down(_cfg.StrikeKey) && !Allowed) MenuSystem.Toast("Lightning: only in raid");
            UpdateTime();
            UpdateWeather();
            try
            {
                Lightning.Update(GameCamera.Current, Allowed, _cfg.Storm, Mathf.Max(2f, _cfg.StormEvery), Hotkey.Down(_cfg.StrikeKey),
                                 _cfg.BoltColor, _cfg.FlashStrength, _cfg.Thunder);
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.lightning", ex); }
        }

        public override void LateUpdate()
        {
            UpdateSky();
            UpdateScreenPass();
        }

        public override void Draw2D()
        {
            if (!Allowed || Lightning.Flash <= 0f) return;
            try { Lightning.Draw(_cfg.BoltColor, _cfg.Bolts); } catch (Exception ex) { Log.ErrorOnce("atmosphere.bolt", ex); }
        }

        private void ResetRaid()
        {
            _timeOn = false; _clock = null;
            _weatherOn = false; _raidCurve = null;
            SkyBack();
            DropGround();
        }

        // Time of day

        private bool _timeOn, _lockWas;
        private int _month, _day;
        private ITOD_Time _clock;

        private void UpdateTime()
        {
            bool want = _cfg.TimeLock && Allowed;
            try
            {
                if (want)
                {
                    var sky = TODSkyProvider.IsAvailable ? TODSkyProvider.Instance : null;
                    var clock = sky?.CurrentTime;
                    var cycle = sky?.Cycle;
                    if (clock == null || cycle == null) return;
                    if (!_timeOn || !Bridge.Same(clock, _clock))
                    {
                        _timeOn = true;
                        _clock = clock;
                        _lockWas = clock.LockCurrentTime;
                        _month = _day = 0;
                    }
                    clock.LockCurrentTime = true;
                    if (!_lockWas && (cycle.Month != _month || cycle.Day != _day) && clock.GameDateTime != null)
                    {
                        clock.AddSeconds(0f);
                        _month = cycle.Month;
                        _day = cycle.Day;
                    }
                    if (_cfg.TimeSpeed > 0.01f) _cfg.Hour = Mathf.Repeat(_cfg.Hour + _cfg.TimeSpeed * Time.deltaTime / 60f, 24f);
                    cycle.Hour = Mathf.Repeat(_cfg.Hour, 24f);
                }
                else if (_timeOn)
                {
                    _timeOn = false;
                    if (_clock != null) _clock.LockCurrentTime = _lockWas;
                    _clock = null;
                }
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.time", ex); }
        }

        private static string Clock(float hour)
        {
            int minutes = Mathf.RoundToInt(Mathf.Repeat(hour, 24f) * 60f) % (24 * 60);
            return (minutes / 60).ToString("00") + ":" + (minutes % 60).ToString("00");
        }

        // Weather

        private bool _weatherOn;
        private WeatherDebug _own;
        private IWeatherCurve _ownCurve, _raidCurve;

        private static readonly (string Name, float Clouds, float Rain, float Lightning, float Fog, float Wind)[] Presets =
        {
            ("Clear",      -1f,   0f,    0f,   0.001f, 0.5f),
            ("Cloudy",      0.3f, 0f,    0f,   0.002f, 1.5f),
            ("Overcast",    1f,   0f,    0f,   0.004f, 2f),
            ("Light rain",  0.9f, 0.35f, 0f,   0.004f, 2f),
            ("Storm",       1.3f, 1f,    0.6f, 0.01f,  4f),
            ("Foggy",       0.5f, 0f,    0f,   0.05f,  0.5f),
        };

        private const string RaidsOwn = "Raid's own", Custom = "Custom";
        private static string[] _presetItems;

        private static void ApplyPreset(string name)
        {
            _cfg.Preset = name;
            if (name == RaidsOwn) { _cfg.OvClouds = _cfg.OvRain = _cfg.OvFog = _cfg.OvWind = _cfg.OvLightning = false; return; }
            foreach (var p in Presets)
            {
                if (p.Name != name) continue;
                _cfg.OvClouds = _cfg.OvRain = _cfg.OvFog = _cfg.OvWind = _cfg.OvLightning = true;
                _cfg.Clouds = p.Clouds; _cfg.Rain = p.Rain; _cfg.Lightning = p.Lightning; _cfg.Fog = p.Fog; _cfg.Wind = p.Wind;
                return;
            }
        }

        private void UpdateWeather()
        {
            bool want = _cfg.Weather && AnyOverride && Allowed;
            try
            {
                var wc = WorldSky.Weather;
                if (wc == null) { _weatherOn = false; return; }
                if (want)
                {
                    if (_own == null) { _own = new WeatherDebug(); _ownCurve = new IWeatherCurve.Il2CppProxy(_own.Pointer); }
                    var now = wc._backendWeatherCurve;
                    bool ours = Bridge.Same(now, _own);
                    if (!ours) _raidCurve = now;
                    if (_raidCurve == null) return;
                    _own.CopyParams(_raidCurve);
                    if (_cfg.OvClouds) _own.CloudDensity = Mathf.Clamp(_cfg.Clouds, -1f, 1.5f);
                    if (_cfg.OvRain) _own.Rain = Mathf.Clamp01(_cfg.Rain);
                    if (_cfg.OvLightning) _own.LightningThunderProbability = Mathf.Clamp01(_cfg.Lightning);
                    if (_cfg.OvFog) _own.Fog = Mathf.Clamp(_cfg.Fog, 0f, 0.1f);
                    if (_cfg.OvWind) _own.WindMagnitude = Mathf.Clamp(_cfg.Wind, 0f, 5f);
                    if (!ours) wc._backendWeatherCurve = _ownCurve;
                    _weatherOn = true;
                }
                else if (_weatherOn)
                {
                    _weatherOn = false;
                    if (_raidCurve != null && Bridge.Same(wc._backendWeatherCurve, _own)) wc._backendWeatherCurve = _raidCurve;
                    _raidCurve = null;
                }
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.weather", ex); }
        }

        // Sky colors and sliders

        private PbrSky _painted;
        private int _paintSig;
        private readonly List<Action> _undo = new List<Action>();

        private void UpdateSky()
        {
            WorldSky.AmbientTint = Allowed && _cfg.Ambient.On ? Fill : null;
            try
            {
                var sky = WorldSky.Sky;
                if (!Bridge.Same(sky, _painted)) { SkyBack(); _painted = sky; }
                if (sky == null) return;

                int sig = Allowed && (AnySkyTint || SkySlidersMoved) ? Signature() : 0;
                if (sig != _paintSig)
                {
                    _paintSig = sig;
                    Unpaint();
                    if (sig != 0) Paint(sky.Profile);
                }
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.sky", ex); }
        }

        private void SkyBack()
        {
            _paintSig = 0;
            Unpaint();
            _painted = null;
        }

        private void Unpaint()
        {
            foreach (var back in _undo)
                try { back(); } catch (Exception ex) { Log.ErrorOnce("atmosphere.sky.back", ex); }
            _undo.Clear();
        }

        private void Paint(PbrSkyProfile p)
        {
            if (p == null) return;
            var day = p._dayParameters;
            var night = p._nightParameters;
            var moon = p._moon;
            var stars = p._stars;
            Grad(_cfg.Sky, day._skyColor, g => day._skyColor = g);
            Grad(_cfg.Sky, night._skyColor, g => night._skyColor = g, SkyLift);
            Grad(_cfg.Sky, moon._haloColor, g => moon._haloColor = g);
            Grad(_cfg.Light, day._lightColor, g => day._lightColor = g);
            Grad(_cfg.Light, night._lightColor, g => night._lightColor = g);

            var clouds = WorldSky.Clouds;
            if (clouds != null) Grad(_cfg.CloudTint, clouds._ambientColor, g => clouds._ambientColor = g);
            var layer = WorldSky.Weather?._cloudLayer?.LayerA;
            if (layer != null && _cfg.CloudTint.On)
            {
                Color own = layer.Tint;
                _undo.Add(() => layer.Tint = own);
                layer.Tint = Toned(own, _cfg.CloudTint, 0f);
            }

            Scale(_cfg.Stars, stars._brightness, v => stars._brightness = v);
            Scale(_cfg.MoonSize, moon._meshSize, v => moon._meshSize = v);
            Scale(_cfg.MoonBrightness, moon._meshBrightness, v => moon._meshBrightness = v);
            Scale(_cfg.MoonHalo, moon._haloSize, v => moon._haloSize = v);

            if (!_cfg.Light.On && !Moved(_cfg.SkyBrightness) && !Moved(_cfg.SkyContrast)) return;
            var was = p._harmonicsParameters;
            var set = p._harmonicsParameters;
            _undo.Add(() => p._harmonicsParameters = was);
            if (_cfg.Light.On) set.LightColor = Tinted(was.LightColor, _cfg.Light, 0f);
            set.BrightnessMinMax = was.BrightnessMinMax * Part(_cfg.SkyBrightness);
            if (Moved(_cfg.SkyContrast)) set.Contrast = Scaled(was.Contrast, Part(_cfg.SkyContrast));
            p._harmonicsParameters = set;
        }

        private static AnimationCurve Scaled(AnimationCurve src, float by)
        {
            Keyframe[] keys = src.keys;
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].m_Value *= by;
                keys[i].m_InTangent *= by;
                keys[i].m_OutTangent *= by;
            }
            return new AnimationCurve(keys) { preWrapMode = src.preWrapMode, postWrapMode = src.postWrapMode };
        }

        private static float Part(float pct) => Moved(pct) ? Mathf.Clamp(pct, 0f, 300f) / 100f : 1f;

        private void Scale(float pct, float own, Action<float> set)
        {
            if (!Moved(pct)) return;
            _undo.Add(() => set(own));
            set(own * Part(pct));
        }

        private void Grad(Tint t, Gradient own, Action<Gradient> set, float lift = 0f)
        {
            if (!t.On || own == null) return;
            _undo.Add(() => set(own));
            set(Tinted(own, t, lift));
        }

        private const float SkyLift = 4f, AmbientLift = 0.004f;

        private static float Eased(Tint t)
        {
            float k = 1f - Mathf.Clamp01(t.Strength / 100f);
            return 1f - k * k;
        }

        private static Color Toned(Color c, Tint t, float lift)
        {
            float k = Eased(t);
            Color.RGBToHSV(t.Color, out float hue, out float sat, out float bright);
            Color.RGBToHSV(c, out _, out float s0, out float v0);
            Color target = Color.HSVToRGB(hue, Mathf.Max(sat * 0.9f, s0), Mathf.Max(v0, lift * bright * k));
            target.a = c.a;
            return Color.Lerp(c, target, k);
        }

        private static Gradient Tinted(Gradient src, Tint t, float lift)
        {
            GradientColorKey[] keys = src.colorKeys;
            for (int i = 0; i < keys.Length; i++) keys[i].color = Toned(keys[i].color, t, lift);
            var g = new Gradient { mode = src.mode };
            g.SetKeys(keys, src.alphaKeys);
            return g;
        }

        private static int Mix(int h, Tint t)
        {
            unchecked { return h * 31 + (t != null && t.On ? t.Color.GetHashCode() * 7 + Mathf.RoundToInt(t.Strength) : 1); }
        }

        private static int Mix(int h, float pct)
        {
            unchecked { return h * 31 + Mathf.RoundToInt(pct * 10f); }
        }

        private static int Signature()
        {
            int h = 17;
            h = Mix(h, _cfg.Sky); h = Mix(h, _cfg.CloudTint); h = Mix(h, _cfg.Light);
            h = Mix(h, _cfg.SkyBrightness); h = Mix(h, _cfg.SkyContrast); h = Mix(h, _cfg.Stars);
            h = Mix(h, _cfg.MoonSize); h = Mix(h, _cfg.MoonBrightness); h = Mix(h, _cfg.MoonHalo);
            return h == 0 ? 1 : h;
        }

        private static readonly WorldSky.AmbientChange Fill = (own, night) =>
        {
            float k = Eased(_cfg.Ambient);
            Color c = Toned(own, _cfg.Ambient, AmbientLift * night) - own * (1f - k);
            return (1f - k, new Color(Mathf.Max(0f, c.r), Mathf.Max(0f, c.g), Mathf.Max(0f, c.b), 1f));
        };

        // Fog

        private const float ClearAir = 1e6f;

        private sealed class FogPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WeatherControllerRs), nameof(WeatherControllerRs.ControlScattering));

            [PatchPostfix]
            private static void Postfix(WeatherControllerRs __instance)
            {
                try
                {
                    bool hidden = Cameras.LightVision.FogHidden;
                    if (!hidden && !(Allowed && Moved(_cfg.FogDensity))) return;
                    var value = __instance._scatteringFog?.VolumeValue;
                    if (value == null) return;
                    var fog = value.Baseline;
                    float thick = hidden ? 0f : Mathf.Clamp(_cfg.FogDensity, 0f, 400f) / 100f;
                    fog.Visibility = Mathf.Min(fog.Visibility / Mathf.Max(thick, 1e-6f), ClearAir);
                    value.Baseline = fog;
                }
                catch (Exception ex) { Log.ErrorOnce("atmosphere.fog.hook", ex); }
            }
        }

        // Sky glow and fog

        private Shader _skyFogShader;
        private bool _skyFogMissing;
        private Material _skyFogMat;
        private Camera _passCam;
        private DepthTextureMode _depthWas;
        private ScreenPasses.Pass _skyPass;

        private const float NightGlow = 4f;

        private static float ExpLevel(float slider) => slider <= 0.5f ? 0f : 0.0005f * Mathf.Pow(2f, Mathf.Clamp(slider, 0f, 100f) / 10f);

        private static bool NightSkyOn => _cfg.StarsAlways || _cfg.Aurora || _cfg.Meteors;

        private void UpdateScreenPass()
        {
            var cam = GameCamera.Current;
            bool sky = _cfg.Sky.On && _cfg.Sky.Strength > 0.5f;
            float flash = Lightning.Flash;
            bool want = Allowed && cam != null && (sky || _cfg.FogTint.On || _cfg.MoonTint.On || _cfg.OwnFog || _cfg.Mist || NightSkyOn || flash > 0.001f);
            try
            {
                if (!want || cam != _passCam) PassDetach();
                if (!want || !_cfg.Mist) DropGround();
                if (!want) return;
                if (_skyFogShader == null)
                {
                    if (_skyFogMissing) return;
                    _skyFogShader = BlissAssets.Get<Shader>("skyfog");
                    if (_skyFogShader == null) { _skyFogMissing = true; Log.Error("Atmosphere: SkyFog shader missing from bliss.bundle"); return; }
                }
                if (_skyFogMat == null) _skyFogMat = new Material(_skyFogShader) { name = "Bliss.SkyFog", hideFlags = HideFlags.DontSave };
                if (_skyPass == null) _skyPass = DrawSkyPass;
                if (_passCam == null)
                {
                    _passCam = cam;
                    _depthWas = cam.depthTextureMode;
                    cam.depthTextureMode |= DepthTextureMode.Depth;
                }

                float night = Night();
                float k = Eased(_cfg.Sky);
                Color sc = _cfg.Sky.Color.linear;
                _skyFogMat.SetColor("_SkyColor", new Color(sc.r, sc.g, sc.b, sky ? k : 0f));
                Color gf = Hue(_cfg.FogTint.Color);
                _skyFogMat.SetVector("_GameFog", new Vector4(gf.r, gf.g, gf.b, _cfg.FogTint.On ? Eased(_cfg.FogTint) : 0f));
                SetMoon();
                _skyFogMat.SetFloat("_SkyGlow", ExpLevel(_cfg.SkyGlow) * (1f + NightGlow * night) / Mathf.Max(0.05f, Mathf.Max(sc.r, Mathf.Max(sc.g, sc.b))));
                _skyFogMat.SetColor("_FogColor", _cfg.FogTint.Color.linear);
                _skyFogMat.SetVector("_FogParams", _cfg.OwnFog
                    ? new Vector4(1f / Mathf.Max(1f, _cfg.OwnFogDistance), Mathf.Clamp01(_cfg.OwnFogOpacity / 100f), Mathf.Max(0f, _cfg.OwnFogStart), ExpLevel(_cfg.OwnFogGlow))
                    : Vector4.zero);

                Color fc = _cfg.BoltColor.linear;
                _skyFogMat.SetVector("_Flash", new Vector4(fc.r, fc.g, fc.b, 1f) * (flash * 0.25f));
                Vector3 fd = Lightning.Dir;
                _skyFogMat.SetVector("_FlashDir", new Vector4(fd.x, fd.y, fd.z, 0f));
                if (_cfg.OwnFog && flash > 0f)
                {
                    var fp = _skyFogMat.GetVector("_FogParams");
                    fp.w += flash * 0.03f;
                    _skyFogMat.SetVector("_FogParams", fp);
                }

                _skyFogMat.SetFloat("_Night", NightSkyOn ? night : 0f);
                float stars = Mathf.Clamp(_cfg.StarAmount, 10f, 300f) / 100f;
                _skyFogMat.SetVector("_Stars", _cfg.StarsAlways ? new Vector4(220f, 0.035f * stars, 1.6f, 0f) : Vector4.zero);
                Color a1 = _cfg.AuroraColor.linear, a2 = _cfg.AuroraTop.linear;
                _skyFogMat.SetVector("_Aurora", new Vector4(a1.r, a1.g, a1.b, _cfg.Aurora ? Mathf.Clamp(_cfg.AuroraStrength, 0f, 300f) / 100f * 0.35f : 0f));
                _skyFogMat.SetVector("_Aurora2", new Vector4(a2.r, a2.g, a2.b, 0f));
                UpdateMeteor(night);

                Vector4 mist = _cfg.Mist ? Mist(cam, night) : Vector4.zero;
                _mistOn = mist.z > 0f;
                _skyFogMat.SetVector("_Mist", mist);

                var t = cam.transform;
                float tanY = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
                Vector3 r = t.right, u = t.up, f = t.forward, p = t.position;
                _skyFogMat.SetVector("_CamRight", new Vector4(r.x, r.y, r.z, tanY * cam.aspect));
                _skyFogMat.SetVector("_CamUp", new Vector4(u.x, u.y, u.z, tanY));
                _skyFogMat.SetVector("_CamFwd", new Vector4(f.x, f.y, f.z, 0f));
                _skyFogMat.SetVector("_CamPos", new Vector4(p.x, p.y, p.z, 0f));
                _skyFogMat.SetVector("_UvRect", new Vector4(1f, 1f, 0f, 0f));

                ScreenPasses.Main.Set(ScreenPasses.Sky, _skyPass);
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.pass", ex); PassDetach(); }
        }

        private static readonly int MistTex = Shader.PropertyToID("_MistTex"), FlipSrc = Shader.PropertyToID("_FlipSrc");
        private static readonly int FlakeTex = Shader.PropertyToID("_BlissFlakes"), FlakesOn = Shader.PropertyToID("_BlissFlakesOn");

        private static bool DrawFlakes(CommandBuffer cmd, Camera cam, RenderTextureDescriptor size)
        {
            var snow = Cameras.LightVision.Snow;
            var flakes = snow != null && snow.isActiveAndEnabled ? snow._flakes : null;
            cmd.SetGlobalFloat(FlakesOn, flakes != null ? 1f : 0f);
            if (flakes == null) return false;
            cmd.GetTemporaryRT(FlakeTex, size.width, size.height, 0, FilterMode.Bilinear, RenderTextureFormat.RGB111110Float);
            cmd.SetRenderTarget(FlakeTex);
            cmd.ClearRenderTarget(false, true, Color.green);
            cmd.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.nonJitteredProjectionMatrix);
            foreach (var r in flakes) if (r != null && r.enabled) cmd.DrawRenderer(r, r.sharedMaterial, 0, 0);
            cmd.SetGlobalTexture(FlakeTex, FlakeTex);
            return true;
        }

        private void DrawSkyPass(CommandBuffer cmd, RenderTargetIdentifier src, RenderTargetIdentifier dst, RenderTextureDescriptor size, bool flip)
        {
            bool flakes = DrawFlakes(cmd, _passCam, size);
            cmd.SetGlobalFloat(FlipSrc, flip ? 1f : 0f);
            if (_mistOn)
            {
                cmd.GetTemporaryRT(MistTex, (size.width + 1) / 2, (size.height + 1) / 2, 0, FilterMode.Point, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear);
                cmd.Blit(src, MistTex, _skyFogMat, 1);
                cmd.SetGlobalTexture(MistTex, MistTex);
            }
            cmd.Blit(src, dst, _skyFogMat, 0);
            if (_mistOn) cmd.ReleaseTemporaryRT(MistTex);
            if (flakes) cmd.ReleaseTemporaryRT(FlakeTex);
        }

        private void PassDetach()
        {
            if (_passCam != null)
                try { if ((_depthWas & DepthTextureMode.Depth) == 0) _passCam.depthTextureMode &= ~DepthTextureMode.Depth; } catch { }
            _passCam = null;
        }

        // Ground mist

        private GroundMap _ground;
        private bool _mistOn;

        private Vector4 Mist(Camera cam, float night)
        {
            try
            {
                if (_ground == null) _ground = new GroundMap(LayerMask.GetMask("Terrain", "Water"), LayerMask.GetMask("LowPolyCollider"));
                _ground.Tick(cam.transform.position, Time.time, Time.deltaTime);
                _ground.Bind(_skyFogMat);
                Color c = _cfg.MistColor.linear;
                _skyFogMat.SetColor("_MistColor", new Color(c.r, c.g, c.b, 0.9f));
                float height = Mathf.Clamp(_cfg.MistHeight, 0.5f, 20f);
                return new Vector4(_ground.Top + 8f * height, 1f / height,
                    0.06f * Mathf.Clamp(_cfg.MistDensity, 0f, 400f) / 100f * _ground.Fade, ExpLevel(35f) * (1f + 2f * night));
            }
            catch (Exception ex) { Log.ErrorOnce("atmosphere.mist", ex); return Vector4.zero; }
        }

        private void DropGround()
        {
            if (_ground == null) return;
            try { _ground.Dispose(); } catch (Exception ex) { Log.ErrorOnce("atmosphere.mist.drop", ex); }
            _ground = null;
            _mistOn = false;
        }

        private static float Night()
        {
            try { return WorldSky.Night; }
            catch { return 0f; }
        }

        private static Color Hue(Color c)
        {
            c = c.linear;
            return c / Mathf.Max(0.001f, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
        }

        private const float MoonDegrees = 1.8f;

        private void SetMoon()
        {
            var sky = _cfg.MoonTint.On ? WorldSky.Sky : null;
            if (sky == null) { _skyFogMat.SetVector("_MoonTint", Vector4.zero); return; }
            Vector3 at = sky.MoonDirection;
            float size = sky.Profile._moon._meshSize * MoonDegrees * Mathf.Deg2Rad;
            Color c = Hue(_cfg.MoonTint.Color);
            _skyFogMat.SetVector("_MoonAt", new Vector4(at.x, at.y, at.z, 1f / Mathf.Max(size, 1e-3f)));
            _skyFogMat.SetVector("_MoonTint", new Vector4(c.r, c.g, c.b, Eased(_cfg.MoonTint)));
        }

        // Shooting stars

        private float _meteorNext, _meteorStart, _meteorLength;
        private Vector3 _meteorFrom, _meteorTo;

        private void UpdateMeteor(float night)
        {
            float now = Time.time;
            float every = Mathf.Clamp(_cfg.MeteorEvery, 2f, 120f);
            if (!_cfg.Meteors || night < 0.5f) { _meteorNext = now + every * UnityEngine.Random.Range(0.2f, 1f); _skyFogMat.SetVector("_MeteorEnd", Vector4.zero); return; }
            if (now >= _meteorNext)
            {
                _meteorNext = now + every * UnityEngine.Random.Range(0.5f, 1.5f);
                _meteorStart = now;
                _meteorLength = UnityEngine.Random.Range(0.5f, 1.1f);
                float az = UnityEngine.Random.Range(0f, Mathf.PI * 2f), el = UnityEngine.Random.Range(25f, 70f) * Mathf.Deg2Rad;
                _meteorFrom = new Vector3(Mathf.Cos(el) * Mathf.Sin(az), Mathf.Sin(el), Mathf.Cos(el) * Mathf.Cos(az));
                Vector3 down = (Vector3.down - _meteorFrom * Vector3.Dot(Vector3.down, _meteorFrom)).normalized;
                Vector3 way = Quaternion.AngleAxis(UnityEngine.Random.Range(-70f, 70f), _meteorFrom) * down;
                float span = UnityEngine.Random.Range(12f, 28f) * Mathf.Deg2Rad;
                _meteorTo = (_meteorFrom * Mathf.Cos(span) + way * Mathf.Sin(span)).normalized;
            }
            float t = (now - _meteorStart) / _meteorLength;
            if (t < 0f || t > 1f) { _skyFogMat.SetVector("_MeteorEnd", Vector4.zero); return; }
            float fade = Mathf.Sin(t * Mathf.PI);
            _skyFogMat.SetVector("_Meteor", new Vector4(_meteorFrom.x, _meteorFrom.y, _meteorFrom.z, t));
            _skyFogMat.SetVector("_MeteorEnd", new Vector4(_meteorTo.x, _meteorTo.y, _meteorTo.z, 1.4f * fade * night));
        }

        // Saved looks

        private static readonly string[] NotInLook = { "Looks", "Migrated", "TimeKey", "WeatherKey", "StrikeKey" };
        private static readonly string[] NotInFxLook = { "FilterKey" };

        private static readonly (string Name, string Atmosphere, string Fx)[] BuiltIn =
        {
            ("Purple night",
             @"{""TimeLock"":true,""Hour"":23.5,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":0.1,""OvRain"":true,""Rain"":0,
                ""Sky"":{""On"":true,""Color"":""#6A3DF5FF"",""Strength"":70},""SkyGlow"":55,""CloudTint"":{""On"":true,""Color"":""#B48CFFFF"",""Strength"":60},
                ""Ambient"":{""On"":true,""Color"":""#7A5CFFFF"",""Strength"":50},""FogTint"":{""On"":true,""Color"":""#9A6BFFFF"",""Strength"":60},
                ""OwnFog"":true,""OwnFogDistance"":220,""OwnFogOpacity"":65,""OwnFogGlow"":45}",
             @"{""Fireflies"":{""On"":true,""Amount"":80,""Size"":100,""Color"":""#B15EFFFF""}}"),
            ("Blood moon",
             @"{""TimeLock"":true,""Hour"":0.5,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":-0.5,""OvRain"":true,""Rain"":0,
                ""Sky"":{""On"":true,""Color"":""#C0182AFF"",""Strength"":75},""SkyGlow"":50,""Light"":{""On"":true,""Color"":""#FF3B3BFF"",""Strength"":60},
                ""Ambient"":{""On"":true,""Color"":""#A01830FF"",""Strength"":45},""FogTint"":{""On"":true,""Color"":""#8A1020FF"",""Strength"":60},
                ""OwnFog"":true,""OwnFogDistance"":260,""OwnFogOpacity"":55,""OwnFogGlow"":40}",
             @"{""Ash"":{""On"":true,""Amount"":80,""Size"":100,""Color"":""#5A1010FF""},""Embers"":{""On"":true,""Amount"":80,""Size"":100,""Color"":""#FF5A20FF""}}"),
            ("Golden hour",
             @"{""TimeLock"":true,""Hour"":19.2,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":-0.2,""OvRain"":true,""Rain"":0,
                ""Sky"":{""On"":true,""Color"":""#FF9A4AFF"",""Strength"":55},""SkyGlow"":30,""Light"":{""On"":true,""Color"":""#FFB060FF"",""Strength"":60},
                ""CloudTint"":{""On"":true,""Color"":""#FFB38AFF"",""Strength"":60}}",
             @"{""Dust"":{""On"":true,""Amount"":80,""Size"":100,""Color"":""#FFD9A0B0""}}"),
            ("Toxic fog",
             @"{""Ambient"":{""On"":true,""Color"":""#6FD94AFF"",""Strength"":40},""FogTint"":{""On"":true,""Color"":""#7CFF4AFF"",""Strength"":70},
                ""OwnFog"":true,""OwnFogDistance"":80,""OwnFogStart"":3,""OwnFogOpacity"":85,""OwnFogGlow"":55}",
             @"{""Dust"":{""On"":true,""Amount"":120,""Size"":120,""Color"":""#B6FF8AB0""}}"),
            ("Winter storm",
             @"{""Winter"":true,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":1,""OvRain"":true,""Rain"":0.8,""OvWind"":true,""Wind"":3,
                ""FogTint"":{""On"":true,""Color"":""#DDE8FFFF"",""Strength"":50},""OwnFog"":true,""OwnFogDistance"":150,""OwnFogOpacity"":70,""OwnFogGlow"":40}",
             @"{""Snow"":{""On"":true,""Amount"":200,""Size"":110,""Color"":""#FFFFFFE6""}}"),
            ("Northern lights",
             @"{""TimeLock"":true,""Hour"":0,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":-1,""OvRain"":true,""Rain"":0,
                ""StarsAlways"":true,""StarAmount"":140,""Aurora"":true,""AuroraStrength"":120,""Meteors"":true,""MeteorEvery"":8,
                ""Sky"":{""On"":true,""Color"":""#2A6BFFFF"",""Strength"":45},""SkyGlow"":40,""MoonSize"":140,
                ""Mist"":true,""MistColor"":""#9FC8FFFF"",""MistHeight"":2.5,""MistDensity"":80}",
             @"{""Sparkles"":{""On"":true,""Amount"":60,""Size"":100,""Color"":""#CFE8FFFF""}}"),
            ("Autumn",
             @"{""TimeLock"":true,""Hour"":17.5,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":0.2,""OvRain"":true,""Rain"":0,
                ""Light"":{""On"":true,""Color"":""#FFB066FF"",""Strength"":50},""SunRays"":180,
                ""Mist"":true,""MistColor"":""#E8D2B8FF"",""MistHeight"":2,""MistDensity"":60}",
             @"{""Leaves"":{""On"":true,""Amount"":120,""Size"":100,""Color"":""#C9772EFF""},""Dust"":{""On"":true,""Amount"":60,""Size"":100,""Color"":""#FFD9A0B0""}}"),
            ("Blossom",
             @"{""TimeLock"":true,""Hour"":9,""Weather"":true,""Preset"":""Custom"",""OvClouds"":true,""Clouds"":-0.5,""OvRain"":true,""Rain"":0,
                ""Sky"":{""On"":true,""Color"":""#FF9AD0FF"",""Strength"":35},""SkyGlow"":20,""Light"":{""On"":true,""Color"":""#FFE0F0FF"",""Strength"":40},""SunRays"":150}",
             @"{""Petals"":{""On"":true,""Amount"":120,""Size"":100,""Color"":""#FFB7D5FF""},""Filter"":true,""Bloom"":60,""Vignette"":25}"),
            ("Thunderstorm",
             @"{""Weather"":true,""Preset"":""Storm"",""OvClouds"":true,""Clouds"":1.3,""OvRain"":true,""Rain"":1,""OvWind"":true,""Wind"":4,""OvFog"":true,""Fog"":0.01,
                ""Storm"":true,""StormEvery"":12,""OwnFog"":true,""FogTint"":{""On"":false,""Color"":""#8A9AB5FF"",""Strength"":50},
                ""OwnFogDistance"":300,""OwnFogOpacity"":50,""OwnFogGlow"":25}", null),
        };

        private string _lookName = "";
        private string[] _lookItems;
        private int _lookSig = -1;
        private float _deleteArmedUntil;

        private static JObject Without(JObject o, string[] keys)
        {
            foreach (var k in keys) o.Remove(k);
            return o;
        }

        private static JObject Snapshot() => new JObject
        {
            ["atmosphere"] = Without(Json.From(_cfg), NotInLook),
            ["worldfx"] = Without(Json.From(WorldFxFeature.Settings_), NotInFxLook),
        };

        private static void ApplyLook(JObject atmo, JObject fx)
        {
            Json.Populate(Without(Json.From(new Config()), NotInLook), _cfg);
            if (atmo != null) Json.Populate(Without((JObject)atmo.DeepClone(), NotInLook), _cfg);
            var live = WorldFxFeature.Settings_;
            Json.Populate(Without(Json.From(new WorldFxFeature.Config()), NotInFxLook), live);
            if (fx != null) Json.Populate(Without((JObject)fx.DeepClone(), NotInFxLook), live);
            MenuSystem.MarkDirty();
        }

        private void LookRows(Ui ui)
        {
            int sig = _cfg.Looks.Count;
            foreach (var k in _cfg.Looks.Keys) sig = sig * 31 + k.GetHashCode();
            if (_lookItems == null || sig != _lookSig)
            {
                _lookSig = sig;
                var names = new List<string>();
                foreach (var b in BuiltIn) names.Add(b.Name);
                var saved = new List<string>(_cfg.Looks.Keys);
                saved.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (var n in saved) if (!names.Contains(n)) names.Add(n);
                _lookItems = names.ToArray();
            }

            int pick = Array.IndexOf(_lookItems, _lookName);
            ui.Tip("Sky, fog, weather and more in one go (save your own below)");
            if (ui.Dropdown("Look", ref pick, _lookItems) && pick >= 0)
            {
                string name = _lookItems[pick];
                _lookName = name;
                try
                {
                    if (_cfg.Looks.TryGetValue(name, out var saved))
                        ApplyLook(saved["atmosphere"] as JObject, saved["worldfx"] as JObject);
                    else
                        foreach (var b in BuiltIn)
                            if (b.Name == name)
                                ApplyLook(JObject.Parse(b.Atmosphere), b.Fx != null ? JObject.Parse(b.Fx) : null);
                    MenuSystem.Toast("Look: " + name);
                }
                catch (Exception ex) { Log.ErrorOnce("atmosphere.look", ex); MenuSystem.Toast("That look didn't load (see log)", error: true); }
            }

            ui.TextField("Look name", ref _lookName, live: true);
            bool armed = Time.unscaledTime < _deleteArmedUntil;
            switch (ui.Buttons("Save look", armed ? "Click again to delete" : "Delete look"))
            {
                case 0:
                {
                    string name = (_lookName ?? "").Trim();
                    if (name.Length == 0) { MenuSystem.Toast("Name the look first", error: true); break; }
                    bool builtIn = false;
                    foreach (var b in BuiltIn) if (b.Name == name) builtIn = true;
                    if (builtIn) { MenuSystem.Toast("That's a built-in look: pick another name", error: true); break; }
                    _cfg.Looks[name] = Snapshot();
                    MenuSystem.MarkDirty();
                    MenuSystem.Toast("Saved look '" + name + "'");
                    break;
                }
                case 1:
                {
                    string name = (_lookName ?? "").Trim();
                    if (!_cfg.Looks.ContainsKey(name)) { MenuSystem.Toast("Only your own saved looks can be deleted", error: true); break; }
                    if (!armed) { _deleteArmedUntil = Time.unscaledTime + 3f; break; }
                    _deleteArmedUntil = 0f;
                    _cfg.Looks.Remove(name);
                    MenuSystem.MarkDirty();
                    MenuSystem.Toast("Deleted look '" + name + "'");
                    break;
                }
            }
        }

        // Menu

        public override void DrawMenu(Ui ui)
        {
            ui.Separator();
            ui.Label("Atmosphere");
            LookRows(ui);

            ui.Tip("Holds the sky at a time you choose");
            ui.Toggle("Time of day", ref _cfg.TimeLock, ref _cfg.TimeKey);
            using (ui.Disabled(!_cfg.TimeLock))
            {
                ui.Slider("Hour", ref _cfg.Hour, 0f, 24f, 1, "h");
                ui.Tip("Game hours per real minute (0 holds the hour)");
                ui.Slider("Time speed", ref _cfg.TimeSpeed, 0f, 60f, 1, " h/min");
            }

            ui.Separator();
            ui.Tip("Your own weather (unticked parts follow the raid)");
            ui.Toggle("Weather", ref _cfg.Weather, ref _cfg.WeatherKey);
            using (ui.Disabled(!_cfg.Weather))
            {
                if (_presetItems == null)
                {
                    var names = new List<string> { RaidsOwn };
                    foreach (var p in Presets) names.Add(p.Name);
                    names.Add(Custom);
                    _presetItems = names.ToArray();
                }
                int pick = Array.IndexOf(_presetItems, _cfg.Preset);
                if (pick < 0) pick = _presetItems.Length - 1;
                if (ui.Dropdown("Preset", ref pick, _presetItems) && _presetItems[pick] != Custom) ApplyPreset(_presetItems[pick]);

                Part(ui, "Clouds", "Cloud cover", ref _cfg.OvClouds, ref _cfg.Clouds, -1f, 1.5f, 1f, 2, "", "-1 clear sky, 1 and up overcast");
                Part(ui, "Rain", "Rain amount", ref _cfg.OvRain, ref _cfg.Rain, 0f, 1f, 100f, 0, "%", null);
                Part(ui, "Fog", "Fog density", ref _cfg.OvFog, ref _cfg.Fog, 0f, 0.1f, 1000f, 1, "", "Raids use about 1 to 6");
                Part(ui, "Wind", "Wind strength", ref _cfg.OvWind, ref _cfg.Wind, 0f, 5f, 1f, 1, "", null);
            }

            ui.Separator();
            ui.Tip("Lightning strikes every so often");
            ui.Toggle("Lightning storm", ref _cfg.Storm);
            using (ui.Disabled(!_cfg.Storm))
            {
                ui.Tip("Average time between strikes");
                ui.Slider("Strike every", ref _cfg.StormEvery, 3f, 120f, 0, " s");
            }
            ui.Tip("Strikes lightning now");
            ui.Keybind("Strike key", ref _cfg.StrikeKey);
            if (ui.Button("Strike now")) { if (Allowed && GameCamera.Current != null) Lightning.Strike(GameCamera.Current, _cfg.Thunder); else MenuSystem.Toast("Lightning: only in raid"); }
            ui.Toggle("Bolts", ref _cfg.Bolts);
            ui.ColorPicker("Lightning color", ref _cfg.BoltColor);
            ui.Slider("Flash strength", ref _cfg.FlashStrength, 0f, 200f, 0, "%");
            ui.Tip("Silent if the game has no thunder sound loaded");
            ui.Slider("Thunder volume", ref _cfg.Thunder, 0f, 100f, 0, "%");

            ui.Separator();
            TintRows(ui, "Sky color", _cfg.Sky, "Tints the sky, day and night");
            using (ui.Disabled(!_cfg.Sky.On))
            {
                ui.Tip("Sky color glow toward the horizon (0 = hue only)");
                ui.Slider("Sky glow", ref _cfg.SkyGlow, 0f, 100f, 0, "");
            }
            TintRows(ui, "Cloud color", _cfg.CloudTint, null);
            TintRows(ui, "Sunlight color", _cfg.Light, "Sun and moon light");
            TintRows(ui, "Ambient color", _cfg.Ambient, "The light that fills shadows");
            ui.Slider("Sky brightness", ref _cfg.SkyBrightness, 25f, 200f, 0, "%");
            ui.Slider("Sky contrast", ref _cfg.SkyContrast, 25f, 200f, 0, "%");
            ui.Tip("Night sky stars");
            ui.Slider("Stars", ref _cfg.Stars, 0f, 300f, 0, "%");

            ui.Separator();
            ui.Tip("Stars over the clouds all night");
            ui.Toggle("Always show stars", ref _cfg.StarsAlways);
            using (ui.Disabled(!_cfg.StarsAlways)) ui.Slider("Star amount", ref _cfg.StarAmount, 10f, 300f, 0, "%");
            ui.Tip("Northern lights at night");
            ui.Toggle("Aurora", ref _cfg.Aurora);
            using (ui.Disabled(!_cfg.Aurora))
            {
                ui.ColorPicker("Aurora color", ref _cfg.AuroraColor);
                ui.ColorPicker("Aurora top color", ref _cfg.AuroraTop);
                ui.Slider("Aurora strength", ref _cfg.AuroraStrength, 10f, 300f, 0, "%");
            }
            ui.Tip("A streak across the night sky now and then");
            ui.Toggle("Shooting stars", ref _cfg.Meteors);
            using (ui.Disabled(!_cfg.Meteors)) ui.Slider("Shooting star every", ref _cfg.MeteorEvery, 2f, 60f, 0, " s");
            TintRows(ui, "Moon color", _cfg.MoonTint, "The moon's own disc");
            ui.Slider("Moon size", ref _cfg.MoonSize, 25f, 300f, 0, "%");
            ui.Slider("Moon brightness", ref _cfg.MoonBrightness, 0f, 300f, 0, "%");
            ui.Tip("The glow around the moon");
            ui.Slider("Moon halo", ref _cfg.MoonHalo, 0f, 300f, 0, "%");

            ui.Separator();
            TintRows(ui, "Fog color", _cfg.FogTint, "Tints the distance haze and fog");
            ui.Tip("Extra haze and fog on top of the weather");
            ui.Slider("Fog thickness", ref _cfg.FogDensity, 0f, 300f, 0, "%");
            if (Bliss.Features.Cameras.LightVision.FogHidden && (_cfg.FogTint.On || Mathf.Abs(_cfg.FogDensity - 100f) > 0.5f))
            {
                ui.Warning();
                ui.Label("Thermal vision's No fog is hiding the fog");
            }
            ui.Tip("Fog in the fog color, day or night");
            ui.Toggle("Colored fog", ref _cfg.OwnFog);
            using (ui.Disabled(!_cfg.OwnFog))
            {
                ui.Tip("How far until the fog is mostly thick");
                ui.Slider("Fog distance", ref _cfg.OwnFogDistance, 10f, 1000f, 0, " m");
                ui.Tip("Clear air around you before the fog starts");
                ui.Slider("Fog start", ref _cfg.OwnFogStart, 0f, 100f, 0, " m");
                ui.Slider("Fog opacity", ref _cfg.OwnFogOpacity, 5f, 100f, 0, "%");
                ui.Tip("Fog brightness at night");
                ui.Slider("Fog glow", ref _cfg.OwnFogGlow, 0f, 100f, 0, "");
            }
            ui.Tip("Low fog that stays on the ground and floors");
            ui.Toggle("Ground mist", ref _cfg.Mist);
            using (ui.Disabled(!_cfg.Mist))
            {
                ui.ColorPicker("Mist color", ref _cfg.MistColor);
                ui.Tip("How high the mist reaches");
                ui.Slider("Mist height", ref _cfg.MistHeight, 0.5f, 15f, 1, " m");
                ui.Slider("Mist thickness", ref _cfg.MistDensity, 10f, 400f, 0, "%");
            }
            ui.Tip("Back to the raid's own look");
            if (ui.Button("Reset sky and fog"))
            {
                _cfg.Sky.On = _cfg.CloudTint.On = _cfg.Light.On = _cfg.Ambient.On = _cfg.FogTint.On = _cfg.OwnFog = false;
                _cfg.MoonTint.On = _cfg.Mist = _cfg.StarsAlways = _cfg.Aurora = _cfg.Meteors = false;
                _cfg.SkyBrightness = _cfg.SkyContrast = _cfg.Stars = _cfg.FogDensity = 100f;
                _cfg.MoonSize = _cfg.MoonBrightness = _cfg.MoonHalo = 100f;
                MenuSystem.MarkDirty();
            }
        }

        private static void Part(Ui ui, string label, string sliderLabel, ref bool on, ref float value, float min, float max, float scale, int decimals, string suffix, string tip)
        {
            if (ui.Toggle(label, ref on)) _cfg.Preset = Custom;
            using (ui.Disabled(!on))
            {
                float v = value * scale;
                if (tip != null) ui.Tip(tip);
                if (ui.Slider(sliderLabel, ref v, min * scale, max * scale, decimals, suffix)) { value = v / scale; _cfg.Preset = Custom; }
            }
        }

        private static void TintRows(Ui ui, string label, Tint t, string tip)
        {
            if (tip != null) ui.Tip(tip);
            ui.Toggle(label, ref t.On);
            using (ui.Disabled(!t.On))
            {
                string what = label.Replace(" color", "");
                ui.ColorPicker(what + " tint", ref t.Color);
                ui.Slider(what + " strength", ref t.Strength, 0f, 100f, 0, "%");
            }
        }
    }
}
