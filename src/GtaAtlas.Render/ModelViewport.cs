using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CodeWalker;
using CodeWalker.GameFiles;
using CodeWalker.Rendering;
using CodeWalker.World;
using SharpDX;
using SharpDX.Direct3D11;

namespace GtaAtlas.Render
{
    /// <summary>
    /// CodeWalker renderer hosted as a child control (<c>TopLevel = false</c>). Shows one <see cref="PreviewSource"/> at a
    /// time: left drag orbits, right/middle drag pans, wheel zooms, double-click or R resets the camera. In scenes WASD
    /// and QE also fly (Shift goes faster).
    /// Owns its D3D device; <see cref="Close"/> (or disposing the parent) releases it. GPU copies of models that are no
    /// longer drawn are evicted by the upstream renderable cache (1 s unused), pumped by the content thread.
    /// </summary>
    public sealed class ModelViewport : Form, DXForm
    {
        private readonly GameAssets _assets;
        private readonly Renderer _renderer;
        private readonly Camera _camera;
        private readonly Entity _target = new();
        private readonly Stopwatch _frameTimer = new();
        private readonly bool _initOk;

        private volatile bool _sceneOpen;
        private volatile bool _hidden = true;
        private volatile ViewItem _item;
        // Render thread only: what's waiting to be announced by Drawn, since when, and complete frames so far.
        private ViewItem _drawing;
        private readonly Stopwatch _drawingFor = new();
        private int _completeFrames;
        private volatile bool _showBounds;
        private volatile DetailLevel _lod;
        private bool _wireframe;
        private readonly LodFilter _lodFilter = new(); // render thread only
        private readonly PedCache _peds;
        private readonly SemaphoreSlim _loading = new(1); // one load at a time: they share _peds
        private volatile int _request; // bumps on every Show, so stale async loads are dropped
        private readonly HashSet<Keys> _held = []; // flight keys, also read by the render thread
        private volatile bool _rootMotion;
        private volatile SceneEntity _marked;
        private System.Drawing.Point _mouse;
        private MouseButtons _drag;

        public ModelViewport(GameAssets assets, System.Drawing.Size size)
        {
            _assets = assets;
            _peds = new PedCache(assets);
            TopLevel = false;
            ClientSize = size; // the swap chain is created at this size in Renderer.Init
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            BackColor = System.Drawing.Color.Black;

            _renderer = new Renderer(this, assets.Cache);
            _camera = _renderer.camera;
            _initOk = _renderer.Init();

            _renderer.controllightdir = true;
            _renderer.renderskydome = false;
            _renderer.rendercollisionmeshes = false;
            _renderer.renderclouds = false;
            _renderer.rendermoon = false;
            _renderer.renderskeletons = false;
            _renderer.SelectionFlagsTestAll = true; // draw AllModels filtered by SelectionModelDrawFlags, which picks the LOD
            _renderer.RenderedDrawablesListEnable = true; // to find the drawables (wheels, glass...) whose LOD needs flags
        }

        public Form Form => this;

        /// <summary>Only shows: the mouse goes through to the window underneath, and the camera can't be moved.</summary>
        public bool Passive { get; init; }

        private const int WmNcHitTest = 0x84, HtTransparent = -1;

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (Passive && m.Msg == WmNcHitTest)
                m.Result = HtTransparent;
            else
                base.WndProc(ref m);
        }

        /// <summary>The renderer draws every pixel; erasing first would show an empty view until its next frame.</summary>
        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!_sceneOpen)
                base.OnPaintBackground(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            _hidden = !Visible;
        }

        /// <summary>Clip transport. It also runs a ped's idle stance, which has no <see cref="HasClip"/>.</summary>
        public Playback Playback { get; } = new();

        /// <summary>A clip is being shown, so its time can be controlled.</summary>
        public bool HasClip => _item is { IsClip: true, Clip.Duration: > 0 };

        /// <summary>What the clip shown moves; null without one.</summary>
        public ClipTarget? ClipTarget => _item is { IsClip: true, Clip: { } clip } ? clip.Target : null;

        public bool HasSkeleton => _item?.HasSkeleton == true;

        /// <summary>The ped shown, dressed or playing a clip; else null.</summary>
        public PedModel Ped => _item?.Ped;

        /// <summary>The interior or map file shown; else null.</summary>
        public SceneModel Scene => _item?.Scene;

        /// <summary>Lets a clip carry its ped around, instead of playing on the spot.</summary>
        public bool RootMotion
        {
            get => _rootMotion;
            set => _rootMotion = value;
        }

        /// <summary>Raised (on the UI thread) when the shown model is ready or failed to load; argument is an error or null.</summary>
        public event EventHandler<string> ItemLoaded;

        /// <summary>
        /// Raised (on the UI thread) once per <see cref="Show"/>, after a frame with all its models and textures.
        /// </summary>
        public event EventHandler Drawn;

        public bool HasItem => _item != null;

        /// <summary>Levels the shown model has (its main drawable's); High only when nothing is shown.</summary>
        public IReadOnlyList<DetailLevel> AvailableLods => _item?.Lods ?? [DetailLevel.High];

        /// <summary>Requested level of detail; drawables lacking it show the nearest level (<see cref="ModelLods.Effective"/>).</summary>
        public DetailLevel Lod
        {
            get => _lod;
            set => _lod = value;
        }

        public bool Wireframe
        {
            get => _wireframe;
            set
            {
                _wireframe = value;
                if (_renderer.shaders != null) // created with the device
                    _renderer.shaders.wireframe = value;
            }
        }

        /// <summary>Draws the model's bounding box.</summary>
        public bool ShowBounds
        {
            get => _showBounds;
            set => _showBounds = value;
        }

        /// <summary>Draws bones of models that have a skeleton (peds, vehicles, some props).</summary>
        public bool ShowSkeleton
        {
            get => _renderer.renderskeletons;
            set => _renderer.renderskeletons = value;
        }

        /// <summary>Loads and shows something; <see cref="ItemLoaded"/> tells when it's there.</summary>
        /// <param name="keepCamera">For a variation of what's shown: it stays, with the camera, until the new one is ready.</param>
        public void Show(PreviewSource source, bool keepCamera = false)
        {
            var request = ++_request;
            keepCamera &= _item != null; // nothing framed yet
            if (!keepCamera)
                _item = null;
            _marked = null;
            Task.Run(async () =>
            {
                await _assets.Ready.ConfigureAwait(false);
                await _loading.WaitAsync().ConfigureAwait(false);
                try
                {
                    return request == _request ? ViewItem.Load(_assets, source, _peds) : null;
                }
                finally
                {
                    _loading.Release();
                }
            }).ContinueWith(t =>
            {
                if (request != _request || IsDisposed)
                    return;
                if (t.IsFaulted)
                {
                    ItemLoaded?.Invoke(this, t.Exception?.GetBaseException().Message);
                    return;
                }
                Playback.Load(t.Result.Clip?.Duration ?? 0);
                _item = t.Result;
                if (!keepCamera)
                    ResetCamera();
                ItemLoaded?.Invoke(this, null);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        public void Clear()
        {
            ++_request;
            _item = null;
            _marked = null;
        }

        /// <summary>Frames the whole model from the default angle.</summary>
        public void ResetCamera()
        {
            _marked = null;
            if (_item is { } item)
                Frame(item, item.Boxes);
        }

        /// <summary>Moves the camera to one entity of the scene and marks it with a box.</summary>
        public void Focus(SceneEntity entity)
        {
            if (_item is not { Scene: not null } item)
                return;
            _marked = entity;
            // Small things would fill the view with no context around them.
            var extent = new Vector3(Math.Max(1.5f, entity.Radius));
            Frame(item, [new BoundingBox(entity.Center - extent, entity.Center + extent)]);
        }

        /// <summary>Puts the camera inside a room, at eye height, looking along its longer side.</summary>
        public void EnterRoom(SceneRoom room)
        {
            if (!_sceneOpen || _item?.Scene == null)
                return;
            _marked = null;
            var eye = (room.BBMin + room.BBMax) * 0.5f;
            eye.Z = room.BBMin.Z + Math.Min(1.7f, (room.BBMax.Z - room.BBMin.Z) * 0.6f);
            var size = room.BBMax - room.BBMin;
            var alongX = size.X > size.Y;
            lock (_renderer.RenderSyncRoot)
            {
                _camera.TargetRotation = _camera.CurrentRotation = new Vector3(alongX ? MathUtil.PiOverTwo : 0, 0, 0);
                _camera.Update(0); // computes ViewDirection for the angle
                // Back from the middle, but short of the end: many rooms have furniture or a wall there.
                _target.Position = eye - _camera.ViewDirection * 0.3f * (alongX ? size.X : size.Y);
                _camera.TargetDistance = _camera.CurrentDistance = InsideDistance;
                ClipPlanes(InsideDistance);
            }
        }

        /// <summary>Orbit distance that amounts to looking around from the target.</summary>
        private const float InsideDistance = 0.05f;

        /// <summary>Below this the wheel moves the camera forward instead of closing in on the target.</summary>
        private const float DollyDistance = 0.6f;

        private void Frame(ViewItem item, IReadOnlyList<BoundingBox> boxes)
        {
            if (!_sceneOpen)
                return;
            lock (_renderer.RenderSyncRoot)
            {
                if (Passive)
                    _camera.FieldOfView = ThumbnailRenderer.FieldOfView; // it takes the place of a thumbnail
                _camera.TargetRotation = _camera.CurrentRotation = new Vector3(item.FrontYaw, item.FrontPitch, 0);
                _camera.UpdateProj = true;
                _camera.Update(0); // computes ViewMatrix for the angle
                var (target, distance) = Framing.Fit(boxes, _camera.ViewMatrix, _camera.FieldOfView, _camera.AspectRatio, Passive ? 0.94f : 0.86f);
                _target.Position = target;
                _camera.TargetDistance = _camera.CurrentDistance = distance;
                ClipPlanes(distance);
            }
        }

        private void ClipPlanes(float distance)
        {
            _camera.ZNear = _item?.Scene != null ? Math.Max(0.05f, distance * 0.002f) : Math.Clamp(distance * 0.01f, 0.005f, 1f);
            _camera.UpdateProj = true;
        }

        /// <summary>Colour behind the model.</summary>
        public System.Drawing.Color Background
        {
            get => BackColor;
            set
            {
                BackColor = value;
                ApplyBackground();
            }
        }

        private void ApplyBackground() => _renderer.DXMan.SetClearColour(System.Drawing.Color.FromArgb(255, BackColor));

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_initOk)
                _renderer.Start();
        }

        public void InitScene(Device device)
        {
            _renderer.DeviceCreated(device, ClientSize.Width, ClientSize.Height);
            _renderer.shaders.deferred = false;
            _renderer.shaders.wireframe = _wireframe;
            _renderer.shaders.hdr = false; // the HDR target is cleared to a hardcoded blue; without it DXManager.clearcolour is used
            ApplyBackground();

            _camera.FollowEntity = _target;
            _target.Orientation = Quaternion.LookAtLH(Vector3.Zero, Vector3.Up, Vector3.ForwardLH);

            _sceneOpen = true;
            new Thread(ContentLoop) { IsBackground = true, Name = "ModelViewport content" }.Start();
            _frameTimer.Start();
            BeginInvoke(ResetCamera);
        }

        /// <summary>Uploads loaded meshes/textures to the GPU (the renderable cache needs its own pump).</summary>
        private void ContentLoop()
        {
            while (_sceneOpen)
            {
                if (!_renderer.ContentThreadProc())
                    Thread.Sleep(1);
            }
        }

        public void CleanupScene()
        {
            _sceneOpen = false;
            _renderer.DeviceDestroyed();
        }

        public void BuffersResized(int w, int h)
        {
            if (_sceneOpen) // DXManager resizes on any size change, even before the scene exists
                _renderer.BuffersResized(w, h);
        }

        public bool ConfirmQuit() => true;

        public void RenderScene(DeviceContext context)
        {
            if (_hidden || (Passive && _item == null))
            {
                Thread.Sleep(10); // nobody is watching
                return;
            }
            var elapsed = (float)_frameTimer.Elapsed.TotalSeconds;
            _frameTimer.Restart();

            if (!Monitor.TryEnter(_renderer.RenderSyncRoot, 50))
                return;
            try
            {
                var item = _item;
                var lod = _lod;
                item?.Clip?.SetTime(Playback.Advance(elapsed));
                if (item?.Scene != null)
                    Fly(elapsed);
                _renderer.Update(elapsed, _mouse.X, _mouse.Y);
                if (item is { Scene: null })
                    _renderer.AimLight(-_camera.ViewDirection); // a model is looked at from all sides; a scene keeps its sun
                _renderer.BeginRender(context);
                _renderer.RenderSkyAndClouds();
                item?.Render(_renderer, lod, _rootMotion);
                _lodFilter.Apply(_renderer, item, lod);
                _renderer.RenderQueued();
                if (item != null && _showBounds)
                    AddBox(item.BBMin, item.BBMax);
                if (_marked is { } marked)
                    AddBox(marked.Def.BBMin, marked.Def.BBMax);
                if (_renderer.SelectionBoxes.Count > 0)
                    _renderer.RenderSelectionGeometry(MapSelectionMode.Entity);
                _renderer.RenderFinalPass();
                _renderer.EndRender();
                AnnounceDrawn(item);
            }
            finally
            {
                Monitor.Exit(_renderer.RenderSyncRoot);
            }
        }

        /// <summary>Raises <see cref="Drawn"/> once an item is complete, or soon after if some texture never arrives.</summary>
        private void AnnounceDrawn(ViewItem item)
        {
            if (item != _drawing)
            {
                _drawing = item;
                _drawingFor.Restart();
                _completeFrames = 0;
            }
            if (item == null || _completeFrames >= CompleteFrames || !_sceneOpen || _renderer.RenderedDrawables.Count == 0)
                return;
            _completeFrames = _drawingFor.ElapsedMilliseconds > DrawnTimeoutMs ? CompleteFrames
                : item.Pending == 0 && _renderer.FullyLoaded() ? _completeFrames + 1 : 0;
            if (_completeFrames < CompleteFrames)
                return;
            BeginInvoke(() =>
            {
                if (_item == item)
                    Drawn?.Invoke(this, EventArgs.Empty);
            });
        }

        /// <summary>Models about to be evicted still count as loaded in the first frame that draws them again.</summary>
        private const int CompleteFrames = 2;
        private const int DrawnTimeoutMs = 1500;

        private void AddBox(Vector3 min, Vector3 max) => _renderer.SelectionBoxes.Add(new MapBox
        {
            CamRelPos = -_camera.Position,
            BBMin = min,
            BBMax = max,
            Orientation = Quaternion.Identity,
            Scale = Vector3.One,
        });

        /// <summary>Moves the camera by the flight keys held; faster the farther it is from what it looks at.</summary>
        private void Fly(float elapsed)
        {
            var move = Vector3.Zero;
            bool fast;
            lock (_held)
            {
                if (_held.Count == 0)
                    return;
                move.X = Axis(Keys.D, Keys.A);
                move.Y = Axis(Keys.E, Keys.Q);
                move.Z = Axis(Keys.S, Keys.W); // the camera looks down -Z
                fast = _held.Contains(Keys.ShiftKey);
            }
            if (move == Vector3.Zero)
                return;
            var speed = Math.Max(3f, _camera.CurrentDistance * 0.7f) * (fast ? 4 : 1);
            _target.Position += _camera.ViewInvQuaternion.Multiply(Vector3.Normalize(move)) * speed * Math.Min(elapsed, 0.1f);

            float Axis(Keys plus, Keys minus) => (_held.Contains(plus) ? 1 : 0) - (_held.Contains(minus) ? 1 : 0);
        }

        /// <summary>Whether a key flies the camera right now, so it must not trigger a shortcut.</summary>
        public bool IsFlightKey(Keys key) =>
            _item?.Scene != null && key is Keys.W or Keys.A or Keys.S or Keys.D or Keys.Q or Keys.E or Keys.ShiftKey;

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            lock (_held)
                _held.Clear(); // their KeyUp goes elsewhere
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Focus(); // the wheel goes to the focused window
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            _drag |= e.Button;
            _mouse = e.Location;
            Focus();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _drag &= ~e.Button;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var dx = e.X - _mouse.X;
            var dy = e.Y - _mouse.Y;
            _mouse = e.Location;

            if ((_drag & MouseButtons.Left) != 0)
                _camera.MouseRotate(dx, dy);
            else if ((_drag & (MouseButtons.Right | MouseButtons.Middle)) != 0)
            {
                // Pan the orbit target in screen space; speed scales with distance so it tracks the cursor.
                var scale = _camera.CurrentDistance * 2f * (float)Math.Tan(_camera.FieldOfView * 0.5f) / Math.Max(1, ClientSize.Height);
                var move = _camera.ViewInvQuaternion.Multiply(new Vector3(-dx * scale, dy * scale, 0));
                _target.Position += move;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0)
                return;
            if (_item?.Scene != null && _camera.TargetDistance < DollyDistance && (e.Delta > 0 || _camera.TargetDistance <= InsideDistance))
            {
                _target.Position += _camera.ViewDirection * (e.Delta > 0 ? 0.6f : -0.6f);
                return;
            }
            _camera.MouseZoom(e.Delta);
            ClipPlanes(_camera.TargetDistance);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left)
                ResetCamera();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.R && e.Modifiers == Keys.None)
                ResetCamera();
            else if (IsFlightKey(e.KeyCode))
            {
                lock (_held)
                    _held.Add(e.KeyCode);
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            lock (_held)
                _held.Remove(e.KeyCode);
        }
    }
}
