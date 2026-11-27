using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Assets;

namespace SpireTimeMachine.UI;

/// <summary>
/// Non-blocking Godot 4 threaded resource loader for Time Machine UI previews.
/// Uses <see cref="ResourceLoader.LoadThreadedRequest"/> to load uncached monster Spine scenes,
/// event portraits, and card big portraits off the main thread, stores them in
/// <see cref="PreloadManager.Cache"/> once ready, and invokes at most ONE mount callback per tick
/// so preview switches never stall Godot's main loop or FMOD BGM audio.
/// </summary>
internal sealed class UiAsyncAssetLoader
{
    private sealed class PendingRequest
    {
        public string Path { get; init; } = string.Empty;
        public List<(Func<bool> IsStillValid, Action<Resource?> OnLoaded)> Callbacks { get; } = new();
    }

    private readonly Godot.Timer _pollTimer;
    private readonly Dictionary<string, PendingRequest> _pendingByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _pathOrder = new();

    public UiAsyncAssetLoader(Node host)
    {
        _pollTimer = new Godot.Timer
        {
            Name = "StmAsyncAssetPollTimer",
            WaitTime = 0.016,
            OneShot = false,
            Autostart = false
        };
        _pollTimer.Timeout += PollPendingRequests;
        host.AddChild(_pollTimer);
    }

    public void RequestResource<T>(string resPath, Func<bool> isStillValid, Action<T?> onLoaded) where T : Resource
    {
        if (string.IsNullOrWhiteSpace(resPath))
        {
            onLoaded(null);
            return;
        }

        // Fast path: already loaded in PreloadManager.Cache or Godot's ResourceLoader cache.
        if (PreloadManager.Cache.ContainsKey(resPath))
        {
            try
            {
                onLoaded(PreloadManager.Cache.GetAsset<T>(resPath));
            }
            catch
            {
                onLoaded(null);
            }
            return;
        }

        if (ResourceLoader.HasCached(resPath))
        {
            T? cached = ResourceLoader.Load<T>(resPath, null, ResourceLoader.CacheMode.Reuse);
            if (cached != null)
            {
                PreloadManager.Cache.SetAsset(resPath, cached);
            }
            onLoaded(cached);
            return;
        }

        if (!ResourceLoader.Exists(resPath))
        {
            onLoaded(null);
            return;
        }

        if (!_pendingByPath.TryGetValue(resPath, out PendingRequest? req))
        {
            Error err = ResourceLoader.LoadThreadedRequest(resPath, string.Empty, useSubThreads: false, ResourceLoader.CacheMode.Reuse);
            if (err != Error.Ok)
            {
                onLoaded(null);
                return;
            }

            req = new PendingRequest { Path = resPath };
            _pendingByPath[resPath] = req;
            _pathOrder.Add(resPath);
        }

        req.Callbacks.Add((isStillValid, res => onLoaded(res as T)));

        if (_pollTimer.IsStopped() && _pollTimer.IsInsideTree())
        {
            _pollTimer.Start();
        }
    }

    private void PollPendingRequests()
    {
        if (_pathOrder.Count == 0)
        {
            if (!_pollTimer.IsStopped())
            {
                _pollTimer.Stop();
            }
            return;
        }

        // Complete at most ONE resource per tick so heavy Spine/texture instantiation stays spread across frames.
        for (int i = 0; i < _pathOrder.Count; i++)
        {
            string path = _pathOrder[i];
            ResourceLoader.ThreadLoadStatus status = ResourceLoader.LoadThreadedGetStatus(path);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            {
                continue;
            }

            _pathOrder.RemoveAt(i);
            _pendingByPath.Remove(path, out PendingRequest? req);

            Resource? loaded = null;
            if (status == ResourceLoader.ThreadLoadStatus.Loaded)
            {
                try
                {
                    loaded = ResourceLoader.LoadThreadedGet(path);
                    if (loaded != null)
                    {
                        PreloadManager.Cache.SetAsset(path, loaded);
                    }
                }
                catch
                {
                    loaded = null;
                }
            }

            if (req != null)
            {
                foreach ((Func<bool> isStillValid, Action<Resource?> callback) in req.Callbacks)
                {
                    if (isStillValid())
                    {
                        callback(loaded);
                    }
                }
            }

            break;
        }

        if (_pathOrder.Count == 0 && !_pollTimer.IsStopped())
        {
            _pollTimer.Stop();
        }
    }
}
