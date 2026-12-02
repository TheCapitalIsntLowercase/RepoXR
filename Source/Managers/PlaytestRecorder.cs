using System;
using System.Collections;
using System.Threading;
using System.IO;
using System.Linq;
using BepInEx;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace RepoXR.Managers;

/// <summary>
/// Evidence for remote playtests (enable "PlaytestRecording" in the General config section):
/// - logs frame timing every 10 s: average fps, 1% low, worst frame, XR GPU time, dropped frames, refresh rate
/// - saves desktop-mirror screenshots to BepInEx/RepoXR-captures: every 30 s, and when asked via Capture()
/// One instance per scene (created with the other VR managers).
/// </summary>
public class PlaytestRecorder : MonoBehaviour
{
    public static PlaytestRecorder? Instance { get; private set; }

    private const float ReportInterval = 10f;
    private const float PeriodicCaptureInterval = 30f;
    private const int MaxCapturesPerScene = 15;

    private static readonly string CaptureDir = Path.Combine(Paths.BepInExRootPath, "RepoXR-captures");

    private readonly float[] frameTimes = new float[2048];
    private int frameCount;
    private float reportTimer;
    private float captureTimer = 5f;
    private float lastTaggedCapture = -999;
    private int captures;
    private int droppedStart;

    private void Awake()
    {
        Instance = this;
        Directory.CreateDirectory(CaptureDir);
        XRStats.TryGetDroppedFrameCount(out droppedStart);
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        if (frameCount < frameTimes.Length)
            frameTimes[frameCount++] = Time.unscaledDeltaTime;

        reportTimer += Time.unscaledDeltaTime;
        if (reportTimer >= ReportInterval)
            Report();

        captureTimer -= Time.unscaledDeltaTime;
        if (captureTimer <= 0)
        {
            captureTimer = PeriodicCaptureInterval;
            Capture("periodic");
        }
    }

    private void Report()
    {
        reportTimer = 0;
        if (frameCount == 0)
            return;

        var frames = frameTimes.Take(frameCount).OrderByDescending(t => t).ToArray();
        var avg = frames.Average();
        var onePercent = frames.Take(Math.Max(1, frameCount / 100)).Average();
        XRStats.TryGetGPUTimeLastFrame(out var gpu);
        XRStats.TryGetDroppedFrameCount(out var dropped);
        var refresh = XRDevice.refreshRate;

        Logger.LogInfo($"[Perf] scene={SceneManager.GetActiveScene().name} level={(RunManager.instance && RunManager.instance.levelCurrent ? RunManager.instance.levelCurrent.name : "-")} " +
                       $"fps={1 / avg:F1} 1%low={1 / onePercent:F1} worst={frames[0] * 1000:F1}ms gpu={(gpu > 1 ? gpu : gpu * 1000):F1}ms " +
                       $"dropped={dropped - droppedStart} refresh={refresh:F0}Hz eyeScale={XRSettings.eyeTextureResolutionScale:F2} " +
                       $"eyeTex={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight} mode={XRSettings.stereoRenderingMode}");

        droppedStart = dropped;
        frameCount = 0;
    }

    /// <summary>
    /// Save a screenshot of the desktop mirror. Tagged captures are rate limited to one every 3 s.
    /// </summary>
    public void Capture(string tag)
    {
        if (captures >= MaxCapturesPerScene)
            return;

        if (tag != "periodic")
        {
            if (Time.unscaledTime - lastTaggedCapture < 3)
                return;
            lastTaggedCapture = Time.unscaledTime;
        }

        captures++;
        var file = Path.Combine(CaptureDir, $"{DateTime.Now:HHmmss}_{SceneManager.GetActiveScene().name}_{tag}.png");
        StartCoroutine(CaptureAsync(file));
        Logger.LogInfo($"[Capture] {file}");
    }

    /// <summary>
    /// ScreenCapture.CaptureScreenshot encodes the PNG on the main thread, a visible hitch in VR. Read the frame back
    /// asynchronously and encode it on a worker thread instead.
    /// </summary>
    private static IEnumerator CaptureAsync(string file)
    {
        yield return new WaitForEndOfFrame();

        var width = Screen.width;
        var height = Screen.height;
        var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        ScreenCapture.CaptureScreenshotIntoRenderTexture(rt);

        AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, request =>
        {
            RenderTexture.ReleaseTemporary(rt);
            if (request.hasError)
                return;

            var pixels = request.GetData<byte>().ToArray();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                // The capture is upside down on Direct3D
                var stride = width * 4;
                var flipped = new byte[pixels.Length];
                for (var y = 0; y < height; y++)
                    Buffer.BlockCopy(pixels, y * stride, flipped, (height - 1 - y) * stride, stride);

                var png = ImageConversion.EncodeArrayToPNG(flipped, GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height);
                File.WriteAllBytes(file, png);
            });
        });
    }
}
