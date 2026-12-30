using System;

namespace GtaAtlas.Render
{
    /// <summary>
    /// Transport of a clip: position, play/pause, speed, loop. Advanced by the render thread and driven by the UI, so
    /// every member is safe to call from either.
    /// </summary>
    public sealed class Playback
    {
        private readonly object _lock = new();
        private float _duration;
        private float _time;
        private float _speed = 1;
        private bool _playing = true;
        private bool _loop = true;

        /// <summary>Clip length in seconds; 0 when nothing is loaded.</summary>
        public float Duration
        {
            get { lock (_lock) return _duration; }
        }

        /// <summary>Position in seconds, 0 to <see cref="Duration"/>.</summary>
        public float Time
        {
            get { lock (_lock) return _time; }
        }

        public bool Playing
        {
            get { lock (_lock) return _playing; }
            set
            {
                lock (_lock)
                {
                    // Play at the end of a finished clip starts over.
                    if (value && !_playing && !_loop && _time >= _duration)
                        _time = 0;
                    _playing = value;
                }
            }
        }

        public bool Loop
        {
            get { lock (_lock) return _loop; }
            set { lock (_lock) _loop = value; }
        }

        /// <summary>Playback rate; 1 = the clip's own speed.</summary>
        public float Speed
        {
            get { lock (_lock) return _speed; }
            set { lock (_lock) _speed = Math.Clamp(value, 0.05f, 8f); }
        }

        /// <summary>Starts a new clip from the beginning, keeping speed and loop.</summary>
        public void Load(float duration)
        {
            lock (_lock)
            {
                _duration = float.IsFinite(duration) ? Math.Max(0, duration) : 0;
                _time = 0;
                _playing = true;
            }
        }

        /// <summary>Jumps to a position (clamped), without changing play/pause.</summary>
        public void Seek(float time)
        {
            lock (_lock)
                _time = float.IsFinite(time) ? Math.Clamp(time, 0, _duration) : 0;
        }

        /// <summary>Moves on by <paramref name="elapsed"/> real seconds; without loop it stops on the last frame. Returns the position.</summary>
        public float Advance(float elapsed)
        {
            lock (_lock)
            {
                if (!_playing || _duration <= 0)
                    return _time;
                _time += elapsed * _speed;
                if (_time >= _duration)
                {
                    if (_loop)
                        _time %= _duration;
                    else
                    {
                        _time = _duration;
                        _playing = false;
                    }
                }
                return _time;
            }
        }
    }
}
