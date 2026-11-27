using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Logging;

namespace SpireTimeMachine.UI;

/// <summary>Coalesces threaded loads and mounts at most one completed resource per process frame.</summary>
internal sealed class UiAsyncAssetLoader
{
    private readonly Node _host;
    private readonly Dictionary<string, List<Action<Resource?>>> _pending = new(StringComparer.Ordinal);
    private SceneTree? _frameSource;
    private int _hostGeneration;

    public UiAsyncAssetLoader(Node host)
    {
        _host = host;
        host.TreeExiting += () =>
        {
            _hostGeneration++;
            foreach (var subscribers in _pending.Values) subscribers.Clear();
        };
    }

    internal static void Deliver<T>(T? result, Func<bool> isStillValid, Action<T?> onLoaded) where T : Resource
    {
        if (isStillValid()) onLoaded(result);
    }

    public void RequestResource<T>(string resPath, Func<bool> isStillValid, Action<T?> onLoaded) where T : Resource
    {
        int generation = _hostGeneration;
        bool IsCurrent() => generation == _hostGeneration && GodotObject.IsInstanceValid(_host) &&
            _host.IsInsideTree() && !_host.IsQueuedForDeletion() && isStillValid();
        void Complete(Resource? result) => Deliver(result as T, IsCurrent, onLoaded);

        if (!IsCurrent()) return;
        Resource? loaded = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(resPath))
            {
                if (_pending.TryGetValue(resPath, out var subscribers))
                {
                    subscribers.Add(Complete);
                    return;
                }
                if (PreloadManager.Cache.ContainsKey(resPath))
                {
                    loaded = PreloadManager.Cache.GetAsset<Resource>(resPath);
                }
                else if (ResourceLoader.HasCached(resPath))
                {
                    loaded = ResourceLoader.Load(resPath);
                    if (loaded != null) PreloadManager.Cache.SetAsset(resPath, loaded);
                }
                else if (ResourceLoader.Exists(resPath) &&
                    ResourceLoader.LoadThreadedRequest(resPath, useSubThreads: false) == Error.Ok)
                {
                    _pending.Add(resPath, [Complete]);
                    if (_frameSource == null)
                    {
                        _frameSource = _host.GetTree();
                        _frameSource.ProcessFrame += PollPendingRequests;
                    }
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[{ModEntry.ModId}] Failed requesting '{resPath}': {ex.Message}");
        }

        Complete(loaded);
    }

    private void PollPendingRequests()
    {
        foreach (var (path, subscribers) in _pending)
        {
            Resource? loaded = null;
            try
            {
                var status = ResourceLoader.LoadThreadedGetStatus(path);
                if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
                if (status == ResourceLoader.ThreadLoadStatus.Loaded)
                {
                    // Always collect the outstanding Godot request, including after the host exits.
                    loaded = ResourceLoader.LoadThreadedGet(path);
                    if (loaded != null && subscribers.Count > 0) PreloadManager.Cache.SetAsset(path, loaded);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[{ModEntry.ModId}] Failed loading '{path}': {ex.Message}");
            }

            _pending.Remove(path);
            foreach (var complete in subscribers)
            {
                try { complete(loaded); }
                catch (Exception ex)
                {
                    // The resource has been collected. A subscriber failure must not retry it or skip its peers.
                    Log.Warn($"[{ModEntry.ModId}] Preview callback failed for '{path}': {ex.Message}");
                }
            }
            break;
        }

        if (_pending.Count == 0 && _frameSource != null)
        {
            _frameSource.ProcessFrame -= PollPendingRequests;
            _frameSource = null;
        }
    }
}
