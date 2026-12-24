using System.Collections.Generic;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using UnityEngine;

namespace Bliss.Features.Fun
{
    [Order(390)]
    public sealed class BulletTimeFeature : Feature
    {
        public sealed class Config
        {
            public bool Enabled;
            public KeyCode Key = KeyCode.None;
            public bool Hold;
            public float Speed = 25f;
            public float Ramp = 0.25f;
        }

        private static readonly Config _cfg = new Config();
        public override string Id => "bullettime";
        public override object Settings => _cfg;
        public override string MenuCard => "Fun";
        public override int MenuOrder => 10;

        private float _scale = 1f;
        private float _baseFixed;
        private bool _owning;

        public override void Update()
        {
            if (!_cfg.Hold && Hotkey.Down(_cfg.Key))
            {
                _cfg.Enabled = !_cfg.Enabled;
                MenuSystem.MarkDirty();
                MenuSystem.Toast(_cfg.Enabled ? "Bullet time on" : "Bullet time off");
            }

            bool allowed = GameState.InRaid && !GameState.Panic;
            bool want = allowed && (_cfg.Enabled || (_cfg.Hold && Hotkey.Held(_cfg.Key)));

            if (!allowed) { Restore(); return; }
            if (!want && !_owning) return;

            if (!_owning)
            {
                if (Mathf.Abs(Time.timeScale - 1f) > 0.001f) return;
                _baseFixed = Time.fixedDeltaTime;
                _scale = 1f;
                _owning = true;
            }

            float target = want ? Mathf.Clamp(_cfg.Speed, 5f, 100f) / 100f : 1f;
            float step = _cfg.Ramp <= 0.01f ? 1f : Time.unscaledDeltaTime / _cfg.Ramp;
            _scale = Mathf.MoveTowards(_scale, target, step);
            Apply(_scale);
            if (!want && _scale >= 1f) Restore();
        }

        private void Apply(float s)
        {
            Time.timeScale = s;
            Time.fixedDeltaTime = _baseFixed * s;
        }

        private void Restore()
        {
            if (!_owning) return;
            _owning = false;
            _scale = 1f;
            Time.timeScale = 1f;
            if (_baseFixed > 0f) Time.fixedDeltaTime = _baseFixed;
        }

        public override void OnSettingsLoaded() { if (!_cfg.Enabled) Restore(); }

        public override void ListActive(List<string> into)
        {
            if (_owning && _scale < 0.999f) into.Add($"bullet time {Mathf.RoundToInt(_scale * 100f)}%");
        }

        public override void DrawMenu(Ui ui)
        {
            ui.Separator();
            ui.Tip("Slows the whole game down, you included");
            ui.Toggle("Bullet time", ref _cfg.Enabled, ref _cfg.Key);
            ui.Tip("Slow only while the key is held down");
            ui.Toggle("Hold key to slow", ref _cfg.Hold);
            ui.Slider("Game speed", ref _cfg.Speed, 5f, 90f, 0, "%");
            ui.Tip("How long it takes to slow down and speed back up");
            ui.Slider("Ease", ref _cfg.Ramp, 0f, 1f, 2, " s");
        }
    }
}
