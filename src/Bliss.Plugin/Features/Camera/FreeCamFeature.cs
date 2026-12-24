using System;
using Bliss.Core;
using Bliss.Game;
using Bliss.Menu;
using Bliss.Render;
using EFT;
using UnityEngine;

namespace Bliss.Features.Cameras
{
    [Order(80)]
    public sealed class FreeCamFeature : Feature
    {
        public sealed class Config
        {
            public KeyCode Key = KeyCode.F6;
            public float Speed = 5f;
            public float Sensitivity = 2f;
            public bool ShowBody = true;
        }

        private readonly Config _cfg = new Config();
        public override string Id => "freecam";
        public override object Settings => _cfg;
        public override string MenuCard => "Camera";
        public override int MenuOrder => 10;

        public override void ListActive(System.Collections.Generic.List<string> into)
        {
            if (Active) into.Add("free cam");
        }

        private bool _active;
        private Vector3 _pos;
        private float _yaw, _pitch;
        private UnityEngine.Camera _cam;
        private Player _player;

        private Transform _camParent;
        private Vector3 _camLocalPos;
        private Quaternion _camLocalRot;

        public static bool Active { get; private set; }

        public override void Init()
        {
            OwnBody.Init();
            Overlay.BeforeDraw += Place;
            UnityEngine.Camera.onPreCull += (UnityEngine.Camera.CameraCallback)new Action<UnityEngine.Camera>(OnPreCull);
        }

        public override void Update()
        {
            if (Hotkey.Down(_cfg.Key)) { if (_active) Stop(); else Start(); }
            if (_active && (!GameState.InRaid || !GameState.CombatAllowed || GameCamera.Current != _cam || _cam == null)) Stop();
            if (!_active) return;
            if (_player != null) OwnBody.Keep();

            if (!MenuSystem.IsOpen)
            {
                _yaw += Input.GetAxisRaw("Mouse X") * _cfg.Sensitivity;
                _pitch = Mathf.Clamp(_pitch - Input.GetAxisRaw("Mouse Y") * _cfg.Sensitivity, -89f, 89f);

                float wheel = Input.mouseScrollDelta.y;
                if (Mathf.Abs(wheel) > 0.01f) { _cfg.Speed = Mathf.Clamp(_cfg.Speed * (wheel > 0 ? 1.25f : 0.8f), 0.5f, 100f); MenuSystem.MarkDirty(); }

                var rot = Quaternion.Euler(_pitch, _yaw, 0f);
                Vector3 move = Vector3.zero;
                if (Input.GetKey(KeyCode.W)) move += rot * Vector3.forward;
                if (Input.GetKey(KeyCode.S)) move -= rot * Vector3.forward;
                if (Input.GetKey(KeyCode.D)) move += rot * Vector3.right;
                if (Input.GetKey(KeyCode.A)) move -= rot * Vector3.right;
                if (Input.GetKey(KeyCode.Space)) move += Vector3.up;
                if (Input.GetKey(KeyCode.C)) move -= Vector3.up;
                float speed = _cfg.Speed;
                if (Input.GetKey(KeyCode.LeftShift)) speed *= 4f;
                if (Input.GetKey(KeyCode.LeftAlt)) speed *= 0.25f;
                _pos += move * (speed * Time.unscaledDeltaTime);
            }
        }

        private void Start()
        {
            var cam = GameCamera.Current;
            if (!GameState.InRaid || cam == null) return;
            if (!GameState.CombatAllowed) { MenuSystem.Toast("Free-cam is off: Bliss is in panic mode"); return; }
            _cam = cam;
            _camParent = cam.transform.parent;
            _camLocalPos = cam.transform.localPosition;
            _camLocalRot = cam.transform.localRotation;
            _pos = cam.transform.position;
            var e = cam.transform.rotation.eulerAngles;
            _yaw = e.y; _pitch = e.x > 180f ? e.x - 360f : e.x;
            _active = Active = true;
            InputBlockPatch.BlockForCamera = true;

            _player = _cfg.ShowBody ? GameState.Local : null;
            if (_player != null) OwnBody.Acquire(this, _player);
            MenuSystem.Toast("Free-cam on");
        }

        private void Stop()
        {
            _active = Active = false;
            InputBlockPatch.BlockForCamera = false;
            OwnBody.Release(this);
            _player = null;
            if (_cam != null && _cam.transform.parent == _camParent)
                _cam.transform.localPosition = _camLocalPos;
            if (_cam != null && _cam.transform.parent == _camParent)
                _cam.transform.localRotation = _camLocalRot;
            _cam = null;
            _camParent = null;
            MenuSystem.Toast("Free-cam off");
        }

        private void Place()
        {
            if (!_active || _cam == null) return;
            _cam.transform.SetPositionAndRotation(_pos, Quaternion.Euler(_pitch, _yaw, 0f));
        }

        private void OnPreCull(UnityEngine.Camera cam)
        {
            if (cam == _cam) Place();
        }

        public override void DrawMenu(Ui ui)
        {
            ui.Separator();
            ui.Tip("Fly the camera: WASD, Space and C, Shift fast, Alt slow");
            ui.Keybind("Free-cam key", ref _cfg.Key);
            ui.Slider("Free-cam speed", ref _cfg.Speed, 0.5f, 100f, 1, " m/s");
            ui.Slider("Mouse sensitivity", ref _cfg.Sensitivity, 0.2f, 10f, 1, "");
            ui.Tip("Show your full character while flying");
            ui.Toggle("Show own body", ref _cfg.ShowBody);
            if (ui.Button(_active ? "Stop free-cam" : "Start free-cam")) { if (_active) Stop(); else Start(); }
        }
    }
}
