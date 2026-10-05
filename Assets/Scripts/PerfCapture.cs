using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;

// The game measured from start to stop (the P menu's "Ölçüm başlat / bitir", or Muavin >
// Performans Ölçümü Başlat / Bitir in the editor), the frames with a menu up left out. The
// report (PerfReport.txt: the project folder in the editor, the game's save folder -
// Application.persistentDataPath - in a build) has the frame times' spread and hitches, the CPU
// (main thread work, render thread, waiting for the GPU) and GPU times and which one holds the
// frame back, the main thread split into scripts, physics, animation, particles, UI and
// rendering, each script and camera on its own, the render counters, memory and garbage, the
// markers that spike and the heaviest of all. A plain build has only the frame times, the
// counters and memory; a development build (or the editor) every marker too.
public class PerfCapture : MonoBehaviour
{
    private const float TargetMs = 8f;

    private struct Marker
    {
        public string Name, Category;
        public ProfilerRecorder Recorder;
        public ProfilerMarkerDataUnit Unit;
        public double Sum;
        public long Max;
        public int Frames;     // frames it was read (one found later has fewer)
        public double Mean => Sum / System.Math.Max(1, Frames);
    }

    private readonly List<Marker> markers = new List<Marker>();
    private readonly Dictionary<string, int> byName = new Dictionary<string, int>();
    private readonly FrameTiming[] timing = new FrameTiming[1];
    // Per frame (ms): the frame, CPU total, main thread, its wait for the GPU, render thread, GPU.
    private readonly List<float> frameMs = new List<float>(), cpuMs = new List<float>(), mainMs = new List<float>(),
        waitMs = new List<float>(), renderMs = new List<float>(), gpuMs = new List<float>();
    private int frames;
    private static PerfCapture running;

    public static bool Running => running != null;

    public static string ReportPath => Application.isEditor ? "PerfReport.txt" : Path.Combine(Application.persistentDataPath, "PerfReport.txt");

    public static void Begin()
    {
        if (running != null)
            return;
        GameObject holder = new GameObject("PerfCapture");
        DontDestroyOnLoad(holder);
        running = holder.AddComponent<PerfCapture>();
    }

    // The report written, the measuring over.
    public static void End()
    {
        if (running == null)
            return;
        running.Write();
        Destroy(running.gameObject);
        running = null;
    }

    public static void Toggle()
    {
        if (Running)
            End();
        else
            Begin();
    }

    private void Start()
    {
        FindMarkers();
        TripHud.Toast("Performans ölçülüyor - menüyü kapat, normal oyna; bitirmek için yine P > Ölçümü bitir. Menü açıkken geçen süre sayılmaz.");
    }

    // Every marker there is now, those not yet followed added: a script's own markers ("X.Update()")
    // only appear once it has run with the profiler on, so they're looked for again as it goes.
    private readonly HashSet<string> followed = new HashSet<string>();

    private void FindMarkers()
    {
        var handles = new List<ProfilerRecorderHandle>();
        ProfilerRecorderHandle.GetAvailable(handles);
        foreach (ProfilerRecorderHandle handle in handles)
        {
            ProfilerRecorderDescription d = ProfilerRecorderHandle.GetDescription(handle);
            bool time = d.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds;
            bool count = d.UnitType == ProfilerMarkerDataUnit.Count && d.Category == ProfilerCategory.Render;
            bool bytes = d.UnitType == ProfilerMarkerDataUnit.Bytes && d.Category == ProfilerCategory.Memory;
            if ((!time && !count && !bytes) || !followed.Add(d.Category.Name + "/" + d.Name))
                continue;
            if (!byName.ContainsKey(d.Name))
                byName[d.Name] = markers.Count;
            markers.Add(new Marker { Name = d.Name, Category = d.Category.Name, Unit = d.UnitType, Recorder = ProfilerRecorder.StartNew(d.Category, d.Name, 1) });
        }
    }

    private void LateUpdate()
    {
        if (Time.frameCount % 120 == 0)
            FindMarkers();
        if (UiFocus.MenuOpen)
            return; // the menu it's started and stopped from isn't the game
        frames++;
        frameMs.Add(Time.unscaledDeltaTime * 1000f);
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, timing) > 0)
        {
            FrameTiming t = timing[0];
            cpuMs.Add((float)t.cpuFrameTime);
            mainMs.Add((float)t.cpuMainThreadFrameTime);
            waitMs.Add((float)t.cpuMainThreadPresentWaitTime);
            renderMs.Add((float)t.cpuRenderThreadFrameTime);
            if (t.gpuFrameTime > 0)
                gpuMs.Add((float)t.gpuFrameTime);
        }
        for (int i = 0; i < markers.Count; i++)
        {
            Marker m = markers[i];
            if (!m.Recorder.Valid)
                continue;
            long value = m.Recorder.LastValue;
            m.Sum += value;
            m.Max = System.Math.Max(m.Max, value);
            m.Frames++;
            markers[i] = m;
        }
    }

    private void OnDestroy()
    {
        foreach (Marker m in markers)
            m.Recorder.Dispose();
        markers.Clear();
        if (running == this)
            running = null;
    }

    // --- The report ---

    private int N => Mathf.Max(1, frames);

    private static float Percentile(List<float> values, float p)
    {
        if (values.Count == 0)
            return 0f;
        var sorted = values.OrderBy(v => v).ToList();
        return sorted[Mathf.Clamp(Mathf.CeilToInt(p * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    private static string Spread(List<float> values) => values.Count == 0 ? "ölçülemedi"
        : $"ort {values.Average(),6:F2}  medyan {Percentile(values, 0.5f),6:F2}  %95 {Percentile(values, 0.95f),6:F2}  %99 {Percentile(values, 0.99f),6:F2}  en kötü {values.Max(),6:F2} ms";

    private bool Has(string name) => byName.TryGetValue(name, out int i) && markers[i].Sum > 0;

    // A time marker's average and worst frame (ms).
    private (double avg, double max) Ms(string name)
    {
        if (!byName.TryGetValue(name, out int i))
            return (0, 0);
        return (markers[i].Mean / 1e6, markers[i].Max / 1e6);
    }

    private double CounterAvg(string name) => byName.TryGetValue(name, out int i) ? markers[i].Mean : 0;
    private long CounterMax(string name) => byName.TryGetValue(name, out int i) ? markers[i].Max : 0;

    private static string Row(string label, (double avg, double max) ms) => $"  {label,-34} {ms.avg,7:F2} ms   (en kötü kare {ms.max,6:F2})";

    private static string Mb(double bytes) => $"{bytes / (1024.0 * 1024.0):F1} MB";

    private void Write()
    {
        var text = new StringBuilder();
        string kind = Application.isEditor ? "editör" : Debug.isDebugBuild ? "development build" : "build";
        double seconds = frameMs.Sum() / 1000.0;
        text.AppendLine($"Muavin Sim performans raporu - {System.DateTime.Now:yyyy-MM-dd HH:mm} ({kind})");
        text.AppendLine($"Ölçülen: {frames} kare, {seconds:F1} sn (menü açıkken geçen süre hariç)");
        text.AppendLine($"Sahne: {FindObjectsByType<Renderer>(FindObjectsSortMode.None).Length} renderer, {FindObjectsByType<Light>(FindObjectsSortMode.None).Count(l => l.isActiveAndEnabled)} açık ışık, {FindObjectsByType<Camera>(FindObjectsSortMode.None).Count(c => c.isActiveAndEnabled)} açık kamera, {FindObjectsByType<Rigidbody>(FindObjectsSortMode.None).Count(r => !r.isKinematic)} dinamik rigidbody");
        text.AppendLine($"Saat {WorldEnvironment.Instance?.Hour:0.0}, ekran {Screen.width}x{Screen.height}, kalite {QualitySettings.names[QualitySettings.GetQualityLevel()]}, vSync {QualitySettings.vSyncCount}, hedef fps {Application.targetFrameRate}");
        text.AppendLine($"Sistem: {SystemInfo.processorType} ({SystemInfo.processorCount} çekirdek), {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsMemorySize} MB), {SystemInfo.graphicsDeviceType}");

        // Frame times
        text.AppendLine();
        text.AppendLine("== KARE SÜRESİ ==");
        text.AppendLine($"  Kare      {Spread(frameMs)}");
        if (frameMs.Count > 0)
        {
            float low1 = frameMs.OrderByDescending(v => v).Take(Mathf.Max(1, frameMs.Count / 100)).Average();
            text.AppendLine($"  FPS: ortalama {frames / System.Math.Max(0.001, seconds):F0}, %1 en düşük {1000f / low1:F0}");
            text.AppendLine($"  Takılmalar: >16,7 ms {frameMs.Count(v => v > 16.7f)} kare, >33,3 ms {frameMs.Count(v => v > 33.3f)} kare, >50 ms {frameMs.Count(v => v > 50f)} kare");
        }

        // CPU and GPU
        text.AppendLine();
        text.AppendLine("== CPU / GPU ==");
        var mainWork = mainMs.Select((v, i) => Mathf.Max(0f, v - (i < waitMs.Count ? waitMs[i] : 0f))).ToList();
        text.AppendLine($"  CPU toplam          {Spread(cpuMs)}");
        text.AppendLine($"  Ana thread (iş)     {Spread(mainWork)}");
        text.AppendLine($"  Ana thread bekleme  {Spread(waitMs)}   (GPU / present beklenen süre)");
        text.AppendLine($"  Render thread       {Spread(renderMs)}");
        text.AppendLine($"  GPU                 {Spread(gpuMs)}");
        if (gpuMs.Count > 0 && mainWork.Count > 0)
        {
            int count = Mathf.Min(gpuMs.Count, mainWork.Count);
            int gpuBound = 0;
            for (int i = 0; i < count; i++)
            {
                float cpuSide = Mathf.Max(mainWork[mainWork.Count - count + i], renderMs.Count > 0 ? renderMs[Mathf.Min(renderMs.Count - 1, renderMs.Count - count + i)] : 0f);
                if (gpuMs[gpuMs.Count - count + i] > cpuSide)
                    gpuBound++;
            }
            float cpuAvg = Mathf.Max(mainWork.Average(), renderMs.Count > 0 ? renderMs.Average() : 0f);
            float gpuAvg = gpuMs.Average();
            text.AppendLine($"  Darboğaz: karelerin %{100f * gpuBound / count:F0}'inde GPU, %{100f * (count - gpuBound) / count:F0}'inde CPU");
            text.AppendLine($"  Hedef {TargetMs:0} ms: CPU {cpuAvg:F2} ms ({(cpuAvg <= TargetMs ? "tutuyor" : $"+{cpuAvg - TargetMs:F2} ms fazla")}), GPU {gpuAvg:F2} ms ({(gpuAvg <= TargetMs ? "tutuyor" : $"+{gpuAvg - TargetMs:F2} ms fazla")})");
        }
        else
            text.AppendLine("  GPU süresi okunamadı (Player Settings > Frame Timing Stats kapalı ya da sürücü desteklemiyor).");

        // Main thread split
        if (Has("PlayerLoop"))
        {
            text.AppendLine();
            text.AppendLine("== ANA THREAD DAĞILIMI (kare ortalaması) ==");
            var parts = new (string label, string marker)[]
            {
                ("Script Update", "Update.ScriptRunBehaviourUpdate"),
                ("Script LateUpdate", "PreLateUpdate.ScriptRunBehaviourLateUpdate"),
                ("Script FixedUpdate", "FixedUpdate.ScriptRunBehaviourFixedUpdate"),
                ("Fizik (simülasyon)", "FixedUpdate.PhysicsFixedUpdate"),
                ("Animasyon / skinned mesh", "PostLateUpdate.UpdateAllSkinnedMeshes"),
                ("Animator", "PreLateUpdate.DirectorUpdateAnimationEnd"),
                ("Parçacıklar", "PreLateUpdate.ParticleSystemBeginUpdateAll"),
                ("Renderer güncelleme", "PostLateUpdate.UpdateAllRenderers"),
                ("UI (canvas)", "PostLateUpdate.PlayerUpdateCanvases"),
                ("Ağ (Netcode)", "NetworkManager.NetworkUpdate"),
                ("Render (kameralar)", "Inl_UniversalRenderTotal"),
                ("Render gönderimi", "Inl_ScriptableRenderContext.Submit"),
            };
            double listed = 0;
            foreach ((string label, string marker) in parts)
            {
                if (!Has(marker))
                    continue;
                var ms = Ms(marker);
                if (marker != "Inl_ScriptableRenderContext.Submit")
                    listed += ms.avg;
                text.AppendLine(Row(label, ms));
            }
            var loop = Ms("PlayerLoop");
            text.AppendLine(Row("Oyun döngüsü toplamı (PlayerLoop)", loop));
            text.AppendLine($"  {"Diğer (listede olmayan)",-34} {System.Math.Max(0, loop.avg - listed),7:F2} ms");
            if (Application.isEditor && Has("EditorLoop"))
                text.AppendLine(Row("Editör yükü (build'de yok)", Ms("EditorLoop")));
            if (Has("Gfx.WaitForPresentOnGfxThread"))
                text.AppendLine(Row("GPU'yu bekleme (present)", Ms("Gfx.WaitForPresentOnGfxThread")));
        }

        // Scripts one by one
        var scripts = markers.Where(m => m.Unit == ProfilerMarkerDataUnit.TimeNanoseconds && m.Name.StartsWith("Assembly-CSharp.dll!::") && m.Sum > 0)
            .GroupBy(m => m.Name).Select(g => g.First())
            .OrderByDescending(m => m.Mean).Take(30).ToList();
        if (scripts.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("== SCRIPT'LER (kare ortalaması / en kötü kare) ==");
            foreach (Marker m in scripts)
            {
                string name = m.Name.Substring("Assembly-CSharp.dll!::".Length).Replace(" [Invoke]", "");
                text.AppendLine($"  {m.Mean / 1e6,7:F3} / {m.Max / 1e6,7:F2} ms  {name}");
            }
        }

        // Cameras
        var cameras = markers.Where(m => m.Unit == ProfilerMarkerDataUnit.TimeNanoseconds && m.Name.StartsWith("UniversalRenderPipeline.RenderSingleCameraInternal: ") && m.Sum > 0)
            .GroupBy(m => m.Name).Select(g => g.First()).OrderByDescending(m => m.Mean).ToList();
        if (cameras.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("== KAMERALAR (CPU, kare ortalaması / en kötü kare) ==");
            foreach (Marker m in cameras)
                text.AppendLine($"  {m.Mean / 1e6,7:F2} / {m.Max / 1e6,6:F2} ms  {m.Name.Substring("UniversalRenderPipeline.RenderSingleCameraInternal: ".Length)}");
            foreach ((string label, string marker) in new[] { ("Ana ışık gölgesi", "MainLightShadow"), ("Ek ışık gölgeleri", "AdditionalLightsShadow"), ("Derinlik ön geçişi", "DepthPrepass"), ("Derinlik-normal ön geçişi", "DrawDepthNormalPrepass"), ("SSAO", "SSAO"), ("Opak çizim", "DrawOpaqueObjects"), ("Saydam çizim", "DrawTransparentObjects"), ("Post-process", "PostProcessing"), ("Culling", "CullScriptable") })
            {
                if (Has(marker))
                    text.AppendLine(Row(label, Ms(marker)));
            }
        }

        // Render counters
        text.AppendLine();
        text.AppendLine("== RENDER SAYAÇLARI (kare ortalaması / en çok) ==");
        foreach (Marker m in markers.Where(m => m.Unit == ProfilerMarkerDataUnit.Count && m.Sum > 0).GroupBy(m => m.Name).Select(g => g.First()).OrderBy(m => m.Name))
            text.AppendLine($"  {m.Mean,12:N0} / {m.Max,12:N0}  {m.Name}");

        // Memory
        text.AppendLine();
        text.AppendLine("== BELLEK ==");
        if (byName.ContainsKey("GC Allocated In Frame"))
            text.AppendLine($"  Kare başına çöp (GC alloc): ort {CounterAvg("GC Allocated In Frame") / 1024.0:F1} KB, en çok {CounterMax("GC Allocated In Frame") / 1024.0:F1} KB, saniyede {CounterAvg("GC Allocated In Frame") * frames / System.Math.Max(0.001, seconds) / 1024.0:F0} KB");
        foreach ((string label, string marker) in new[] { ("Toplam kullanılan", "Total Used Memory"), ("Sistem", "System Used Memory"), ("GC (managed)", "GC Used Memory"), ("Grafik", "Gfx Used Memory") })
        {
            if (byName.ContainsKey(marker) && CounterMax(marker) > 0)
                text.AppendLine($"  {label,-18} {Mb(CounterAvg(marker))} (en çok {Mb(CounterMax(marker))})");
        }

        // Spikes
        var spiky = markers.Where(m => m.Unit == ProfilerMarkerDataUnit.TimeNanoseconds && m.Max / 1e6 >= 2.0 && m.Max / 1e6 < 1000 && m.Sum > 0)
            .GroupBy(m => m.Name).Select(g => g.First())
            .OrderByDescending(m => m.Max / 1e6 - m.Mean / 1e6).Take(25).ToList();
        if (spiky.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("== TAKILMAYA SEBEP OLABİLENLER (en kötü kare / ortalama) ==");
            foreach (Marker m in spiky)
                text.AppendLine($"  {m.Max / 1e6,7:F2} / {m.Mean / 1e6,6:F3} ms  [{m.Category}] {m.Name}");
        }

        // Everything, heaviest first
        text.AppendLine();
        text.AppendLine("== EN AĞIR İŞARETLER (ms / kare; iç içe olanlar üst üste sayılır) ==");
        // Some job counters read back as huge times: left out.
        foreach (Marker m in markers.Where(m => m.Unit == ProfilerMarkerDataUnit.TimeNanoseconds && m.Mean / 1e6 >= 0.03 && m.Mean / 1e6 < 1000)
                     .OrderByDescending(m => m.Mean).Take(120))
            text.AppendLine($"  {m.Mean / 1e6,8:F3}  [{m.Category}] {m.Name}");

        File.WriteAllText(ReportPath, text.ToString());
        Debug.Log($"[Perf] Rapor yazıldı: {Path.GetFullPath(ReportPath)}\n{text}");
        TripHud.Toast($"Performans raporu yazıldı: {Path.GetFullPath(ReportPath)}");
    }
}
