using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// Kayıtları iki harita yan yana olacak şekilde oynatır. İki harita aynı senaryonun (aynı siparişler)
// farklı yöntemlerle kaydıdır ve aynı adımda durur, böylece fark gözle görülür.
//
// Robotların hareketi Python simülasyonundan gelir (src/warehouse_mapf/sim.py). Unity sadece çizer.
// Senaryolar configs/export_replay.yaml dosyasında tanımlıdır, kayıtları tools/export_replay.py üretir.
//
// Boşluk oynatır ya da duraklatır, sağ ve sol ok tek adım ilerletir, R başa alır. Tekerlekle yakınlaştırılır,
// sürükleyerek kaydırılır. Robota tıklanınca rotası ve karar bilgisi görünür, Esc seçimi kaldırır. H ısı haritasını açar.
//
// -demo seçeneğiyle açılınca imleç gizlenir ve demo videosu için MovingAI senaryosu kendiliğinden oynatılır.
//
// Python'da y aşağı doğru artar, Unity'de yukarı. Bu yüzden y eksi ile çevrilir.
public class ReplayView : MonoBehaviour
{
    [SerializeField] string replayFolder = "replays";

    static readonly Color[] PolicyColors =
    {
        new Color(0.82f, 0.29f, 0.36f), new Color(0.24f, 0.60f, 0.80f), new Color(0.93f, 0.68f, 0.29f),
        new Color(0.40f, 0.78f, 0.45f), new Color(0.66f, 0.55f, 0.98f),
    };
    static readonly string[] PhaseNames = { "boşta", "rafa gidiyor", "ürünü masaya götürüyor", "parka dönüyor" };
    const float StepsPerSecond = 4f;                       // 1× hızda saniyede oynatılan adım
    static readonly float[] Speeds = { 1f, 2f, 4f, 8f, 16f };

    // ekran düzeni, 720 piksel yüksekliğe göre
    const float RefHeight = 720f;
    const float TopBar = 52f, PaneHeader = 40f, PaneFooter = 78f, BottomBar = 56f, Gap = 4f;
    const float CardWidth = 340f;

    ReplayIndex index;
    int scenario;
    ScenarioInfo Info => index.scenarios[scenario];
    ReplayPane[] panes;
    string loadError;

    float time;
    bool playing;
    float speed = 1f;
    bool showHeat, showOrders = true;
    bool menuOpen, helpOpen, summaryOpen;
    float uiScale = 1f;

    // iki haritanın ortak görünümü (harita koordinatında merkez ve yakınlık)
    Vector2 viewCenter;
    float viewSize, fitSize;
    int dragPane = -1;
    Vector2 pressPos, lastMouse;

    GUIStyle bar, title, text, small, smallRight, big, kpi, button, card, overlay, label, cell, cellBest, center, stationTag;
    Texture2D track, warmTex, eventTex;

    bool Overlay => menuOpen || helpOpen || summaryOpen;

    void Start()
    {
        var art = new ReplayPane.Art
        {
            square = SpriteUtil.Square(), circle = SpriteUtil.Circle(), hollow = SpriteUtil.Ring(64, 0.38f),
            ring = SpriteUtil.Ring(), arrow = SpriteUtil.Arrow(), cross = SpriteUtil.Cross(),
            material = SpriteUtil.UnlitMaterial(),
        };
        var second = new GameObject("Camera 2").AddComponent<Camera>();
        panes = new[] { new ReplayPane(Camera.main, 0f, art), new ReplayPane(second, 10000f, art) };

        string file = Path.Combine(Application.streamingAssetsPath, replayFolder, "index.json");
        if (!File.Exists(file))
        {
            loadError = "replays/index.json yok. Önce: uv run python tools/export_replay.py";
            return;
        }
        index = JsonUtility.FromJson<ReplayIndex>(File.ReadAllText(file));
        panes[0].policy = 0;                          // solda en basit yöntem
        panes[1].policy = index.policies.Length - 1;  // sağda en gelişmiş yöntem
        ShowScenario(0);
        if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-demo") >= 0) StartCoroutine(Demo());
    }

    ReplayRun Load(int policy)
    {
        string name = $"{Info.id}_{index.policies[policy].id}.json";
        return JsonUtility.FromJson<ReplayRun>(File.ReadAllText(Path.Combine(Application.streamingAssetsPath, replayFolder, name)));
    }

    void ShowScenario(int s)
    {
        scenario = s;
        time = 0f;
        playing = false;
        foreach (var p in panes)
        {
            p.selected = -1;
            p.Show(Load(p.policy), p.policy);
        }
        Fit();
        Redraw();
    }

    void SetPolicy(int pane, int policy)
    {
        policy = (policy + index.policies.Length) % index.policies.Length;
        panes[pane].Show(Load(policy), policy);
        Redraw();
    }

    // Demo videosunun akışı. Bütün adımlar kayıttaki adım numarasına bağlıdır, süre makineden bağımsızdır.
    IEnumerator Demo()
    {
        Cursor.visible = false;
        ShowScenario(System.Array.FindIndex(index.scenarios, s => s.id == "big"));
        Vector2 home = viewCenter;
        yield return new WaitForSeconds(12f);           // tam ekrana geçiş ve sistem bildirimi biter

        speed = 2f; playing = true;
        yield return new WaitUntil(() => Step >= 280);
        speed = 1f;
        yield return new WaitUntil(() => Step >= 340);

        // sağda ürün taşıyan bir robot, solda ona en yakın robot seçilir, görünüm oraya yaklaşır
        playing = false;
        var fr = panes[1].run.frames[Step];
        int pick = 0;
        for (int r = 0; r < fr.phase.Length; r++) if (fr.phase[r] == 2 && fr.blocked[r] == 0) { pick = r; break; }
        panes[1].selected = pick;
        panes[0].selected = Nearest(panes[0].run.frames[Step], fr.xs[pick], fr.ys[pick]);
        Redraw();
        float near = fitSize / 3.5f;
        yield return Zoom(() => Follow(pick, near), near, 1.5f);
        yield return new WaitForSeconds(6f);

        playing = true;                                 // kamera robotu izler
        for (float t = 0f; t < 14f; t += Time.deltaTime)
        {
            viewCenter = Vector2.Lerp(viewCenter, Follow(pick, near), Time.deltaTime * 3f);
            ApplyView();
            yield return null;
        }
        foreach (var p in panes) p.selected = -1;
        yield return Zoom(() => home, fitSize, 1.5f);

        showHeat = true; Redraw();
        yield return new WaitUntil(() => Step >= 700);
        speed = 2f;
        yield return new WaitUntil(() => Step >= 980);
        showHeat = false; Redraw();
    }

    // Robot görünümün sağ yarısında kalır, sol üstteki robot kartının altında kalmasın.
    Vector2 Follow(int r, float size)
    {
        var fr = panes[1].run.frames[Step];
        return new Vector2(fr.xs[r] - 0.35f * size * panes[1].cam.aspect, -fr.ys[r]);
    }

    static int Nearest(ReplayFrame fr, int x, int y)
    {
        int best = 0;
        for (int r = 1; r < fr.xs.Length; r++)
            if (Mathf.Abs(fr.xs[r] - x) + Mathf.Abs(fr.ys[r] - y) < Mathf.Abs(fr.xs[best] - x) + Mathf.Abs(fr.ys[best] - y)) best = r;
        return best;
    }

    IEnumerator Zoom(System.Func<Vector2> center, float size, float seconds)
    {
        Vector2 c0 = viewCenter;
        float s0 = viewSize;
        for (float t = 0f; t < seconds; t += Time.deltaTime)
        {
            float k = Mathf.SmoothStep(0f, 1f, t / seconds);
            viewSize = Mathf.Lerp(s0, size, k);
            viewCenter = Vector2.Lerp(c0, center(), k);
            ApplyView();
            yield return null;
        }
        viewSize = size;
        viewCenter = center();
        ApplyView();
    }

    // kamera

    void Layout()
    {
        float bottom = (BottomBar + PaneFooter) / RefHeight;
        float height = 1f - (TopBar + PaneHeader + BottomBar + PaneFooter) / RefHeight;
        float gap = Gap / RefHeight * Screen.height / Screen.width / 2f;
        panes[0].cam.rect = new Rect(0f, bottom, 0.5f - gap, height);
        panes[1].cam.rect = new Rect(0.5f + gap, bottom, 0.5f - gap, height);
    }

    void Fit()
    {
        Layout();
        var run = panes[0].run;
        float aspect = panes[0].cam.aspect;
        // kenarlarda iki hücre boşluk kalır, duvardaki masaların numarası kesilmez
        fitSize = Mathf.Max((run.height + 4f) / 2f, (run.width + 4f) / (2f * aspect));
        viewSize = fitSize;
        viewCenter = new Vector2((run.width - 1) / 2f, -(run.height - 1) / 2f);
        ApplyView();
    }

    void ApplyView()
    {
        foreach (var p in panes)
        {
            p.cam.orthographicSize = viewSize;
            p.cam.transform.position = new Vector3(viewCenter.x + p.offset, viewCenter.y, -10f);
        }
    }

    int PaneAt(Vector2 screen)
    {
        for (int i = 0; i < panes.Length; i++)
            if (panes[i].cam.pixelRect.Contains(screen)) return i;
        return -1;
    }

    void HandleMouse()
    {
        var mouse = Mouse.current;
        if (mouse == null || Overlay) return;
        Vector2 pos = mouse.position.ReadValue();
        int over = PaneAt(pos);

        float scroll = mouse.scroll.ReadValue().y;
        if (over >= 0 && Mathf.Abs(scroll) > 0.01f)
        {
            var cam = panes[over].cam;
            Vector3 before = cam.ScreenToWorldPoint(pos);
            viewSize = Mathf.Clamp(viewSize * (scroll > 0 ? 0.88f : 1f / 0.88f), 3f, fitSize * 1.5f);
            ApplyView();
            Vector3 after = cam.ScreenToWorldPoint(pos);
            viewCenter += (Vector2)(before - after);   // imlecin altındaki nokta yerinde kalsın
            ApplyView();
        }

        if (mouse.leftButton.wasPressedThisFrame && over >= 0) { dragPane = over; pressPos = lastMouse = pos; }
        if (dragPane >= 0 && mouse.leftButton.isPressed)
        {
            var cam = panes[dragPane].cam;
            viewCenter += (Vector2)(cam.ScreenToWorldPoint(lastMouse) - cam.ScreenToWorldPoint(pos));
            ApplyView();
            lastMouse = pos;
        }
        if (dragPane >= 0 && mouse.leftButton.wasReleasedThisFrame)
        {
            var p = panes[dragPane];
            if ((pos - pressPos).magnitude < 6f) { p.selected = p.RobotAt(p.cam.ScreenToWorldPoint(pos)); Redraw(); }
            dragPane = -1;
        }
    }

    // oynatma

    int LastFrame => panes[0].run.frames.Length - 1;
    int Step => Mathf.Clamp(Mathf.FloorToInt(time), 0, LastFrame);

    void Update()
    {
        if (index == null) return;
        Layout();
        HandleMouse();

        var kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.escapeKey.wasPressedThisFrame)
            {
                if (Overlay) menuOpen = helpOpen = summaryOpen = false;
                else foreach (var p in panes) p.selected = -1;
                Redraw();
            }
            if (!Overlay)
            {
                if (kb.spaceKey.wasPressedThisFrame) TogglePlay();
                if (kb.rightArrowKey.wasPressedThisFrame) StepForward();
                if (kb.leftArrowKey.wasPressedThisFrame) { playing = false; Seek(Mathf.Ceil(time) - 1f); }
                if (kb.rKey.wasPressedThisFrame) ResetRun();
                if (kb.hKey.wasPressedThisFrame) { showHeat = !showHeat; Redraw(); }
            }
        }

        if (!playing) return;
        time += speed * StepsPerSecond * Time.deltaTime;
        if (time >= LastFrame)
        {
            time = LastFrame;
            playing = false;
            summaryOpen = true;     // koşu bitince özet ekranı açılır
        }
        Redraw();
    }

    void TogglePlay()
    {
        if (time >= LastFrame) time = 0f;
        playing = !playing;
    }

    void StepForward()
    {
        playing = false;
        Seek(Mathf.Floor(time) + 1f);
    }

    void ResetRun()
    {
        playing = false;
        Seek(0f);
    }

    void Seek(float t)
    {
        time = Mathf.Clamp(t, 0f, LastFrame);
        Redraw();
    }

    void Redraw()
    {
        foreach (var p in panes) p.Apply(time, showOrders, showHeat);
    }

    // arayüz

    // Proje doğrusal renk uzayında, IMGUI ise dokuyu bir kez daha çeviriyor.
    // Renk önce doğrusala çevrilir ki ekranda yazıldığı gibi görünsün.
    static Texture2D Solid(Color c)
    {
        var t = new Texture2D(1, 1);
        var lin = c.linear;
        t.SetPixel(0, 0, new Color(lin.r, lin.g, lin.b, c.a));
        t.Apply();
        return t;
    }

    static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

    void Styles()
    {
        if (bar != null) return;
        bar = new GUIStyle { normal = { background = Solid(new Color(0.04f, 0.045f, 0.06f)) } };
        card = new GUIStyle { normal = { background = Solid(new Color(0.06f, 0.07f, 0.09f, 0.96f)) }, padding = new RectOffset(14, 14, 10, 10) };
        overlay = new GUIStyle { normal = { background = Solid(new Color(0f, 0f, 0f, 0.6f)) } };
        title = new GUIStyle { fontSize = 18, fontStyle = FontStyle.Bold, richText = true, normal = { textColor = Color.white } };
        text = new GUIStyle { fontSize = 14, richText = true, wordWrap = true, normal = { textColor = new Color(0.80f, 0.83f, 0.88f) } };
        small = new GUIStyle(text) { fontSize = 12, normal = { textColor = new Color(0.58f, 0.62f, 0.67f) } };
        smallRight = new GUIStyle(small) { alignment = TextAnchor.MiddleRight };
        label = new GUIStyle(small) { fontSize = 11, wordWrap = true };
        big = new GUIStyle(title) { fontSize = 30 };
        kpi = new GUIStyle(title) { fontSize = 22 };
        button = new GUIStyle(GUI.skin.button) { fontSize = 14, richText = true };
        cell = new GUIStyle(text) { alignment = TextAnchor.MiddleRight, wordWrap = false };
        cellBest = new GUIStyle(cell) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.45f, 0.90f, 0.55f) } };
        center = new GUIStyle(title) { alignment = TextAnchor.MiddleCenter, fontSize = 12 };
        stationTag = new GUIStyle(center) { normal = { background = Solid(ReplayPane.Station), textColor = Color.white } };
        track = Solid(new Color(0.22f, 0.24f, 0.28f));
        warmTex = Solid(new Color(0.95f, 0.79f, 0.30f, 0.45f));
        eventTex = Solid(new Color(0.85f, 0.18f, 0.22f, 0.6f));
    }

    void OnGUI()
    {
        Styles();
        uiScale = Screen.height / RefHeight;
        GUI.matrix = Matrix4x4.Scale(new Vector3(uiScale, uiScale, 1f));
        float w = Screen.width / uiScale, h = RefHeight;

        if (loadError != null) { GUI.Label(new Rect(20, 20, 900, 40), loadError, title); return; }

        GUI.enabled = !Overlay;
        // iki kameranın arasındaki şerit hiçbir kamerayla temizlenmiyor, üstü kapatılır
        GUI.DrawTexture(new Rect((w - Gap) / 2f, 0, Gap, h), bar.normal.background);
        DrawTop(w);
        for (int i = 0; i < panes.Length; i++) DrawPane(i, w, h);
        DrawBottom(w, h);
        GUI.enabled = true;

        if (menuOpen) DrawMenu(w, h);
        if (helpOpen) DrawHelp(w, h);
        if (summaryOpen) DrawSummary(w, h);
    }

    void DrawTop(float w)
    {
        GUI.Box(new Rect(0, 0, w, TopBar), GUIContent.none, bar);
        if (GUI.Button(new Rect(14, 10, 230, 32), $"<b>{Info.title}</b>  ▾", button)) menuOpen = true;
        GUI.Label(new Rect(258, 16, w - 680, 24), Info.about, text);

        string evt = ActiveEvent();
        if (evt != null) GUI.Label(new Rect(w - 410, 16, 300, 24), $"<color=#ff6b6b><b>{evt}</b></color>", text);
        if (GUI.Button(new Rect(w - 100, 10, 40, 32), "Σ", button)) summaryOpen = true;
        if (GUI.Button(new Rect(w - 54, 10, 40, 32), "?", button)) helpOpen = true;
    }

    string ActiveEvent()
    {
        foreach (var e in Info.events)
        {
            if (Step < e.start || Step >= e.start + e.duration) continue;
            int left = e.start + e.duration - Step;
            return e.kind == "block" ? $"Koridor kapalı, {left} adım kaldı" : $"{e.count} robot arızalı, {left} adım kaldı";
        }
        return null;
    }

    void DrawPane(int i, float w, float h)
    {
        var pane = panes[i];
        float half = (w - Gap) / 2f;
        float x = i == 0 ? 0f : half + Gap;
        int p = pane.policy;
        var s = Info.series[p];
        int step = Step;

        // üstte yöntemin adı, değiştirme okları ve sıkışan robot sayısı
        GUI.Box(new Rect(x, TopBar, half, PaneHeader), GUIContent.none, bar);
        if (GUI.Button(new Rect(x + 10, TopBar + 6, 30, 28), "◀", button)) SetPolicy(i, p - 1);
        GUI.Label(new Rect(x + 50, TopBar + 9, half - 260, 26),
            $"<color=#{Hex(PolicyColors[p % PolicyColors.Length])}>●</color> <b>{index.policies[p].label}</b>  {index.policies[p].name}", title);
        if (s.stuck[step] > 0)
            GUI.Label(new Rect(x + half - 200, TopBar + 11, 150, 24), $"<color=#ff6b6b>{s.stuck[step]} robot ilerleyemiyor</color>", small);
        if (GUI.Button(new Rect(x + half - 40, TopBar + 6, 30, 28), "▶", button)) SetPolicy(i, p + 1);

        StationLabels(pane);

        // altta canlı KPI'lar
        float y = h - BottomBar - PaneFooter;
        GUI.Box(new Rect(x, y, half, PaneFooter), GUIContent.none, bar);
        if (step < Info.warmup)
        {
            GUI.Label(new Rect(x + 20, y + 22, half - 40, 30),
                $"Isınma süresi. Ölçüm {Info.warmup}. adımda başlar.", text);
        }
        else
        {
            bool done = s.completed[step] > 0;
            var values = new[]
            {
                (s.completed[step].ToString(), "sipariş teslim edildi"),
                (s.throughput[step].ToString("0.0"), "100 adımda teslim (throughput)"),
                (done ? s.meanTime[step].ToString("0") : "–", "ortalama teslim süresi (adım)"),
                (done ? s.waitPerOrder[step].ToString("0.0") : "–", "sipariş başına bekleme (adım)"),
                (s.conflicts[step].ToString(), "çakışma"),
                (s.distance[step].ToString("0"), "robot başına yol (adım)"),
            };
            float colW = (half - 24) / values.Length;
            for (int k = 0; k < values.Length; k++)
            {
                float cx = x + 14 + k * colW;
                GUI.Label(new Rect(cx, y + 6, colW - 6, 30), values[k].Item1, kpi);
                GUI.Label(new Rect(cx, y + 38, colW - 8, 36), values[k].Item2, label);
            }
        }

        if (pane.selected >= 0) DrawCard(pane, x);
    }

    // Masaların numarası haritada yazılır. Ajan kartındaki masa puanları bu sırayla verilir.
    void StationLabels(ReplayPane pane)
    {
        var run = pane.run;
        Rect view = pane.cam.pixelRect;
        for (int k = 0; k < run.drops.Length; k++)
        {
            var d = run.drops[k];
            int sx = d.x - 1 == 0 ? 0 : d.x + 1 == run.width - 1 ? run.width - 1 : d.x;   // masa, teslimat hücresinin yanında
            Vector3 world = new Vector3(sx + pane.offset, -d.y, 0f);
            Vector3 sp = pane.cam.WorldToScreenPoint(world);
            if (!view.Contains(sp)) continue;
            var r = new Rect(sp.x / uiScale - 9, (Screen.height - sp.y) / uiScale - 9, 18, 18);
            GUI.Label(r, (k + 1).ToString(), stationTag);   // küçük haritada da görünsün diye dolu kutu
        }
    }

    // Seçilen robotun durumu, hedefi, görevi, şu anki eylemi ve kararların gerekçesi
    void DrawCard(ReplayPane pane, float x)
    {
        var run = pane.run;
        var fr = run.frames[Step];
        int r = pane.selected;
        bool broken = System.Array.IndexOf(fr.failed, r) >= 0;
        int phase = fr.phase[r];

        string state = broken ? "<color=#ff6b6b>arızalı, yerinde duruyor</color>"
                     : phase == 0 ? "parkta bekliyor"
                     : fr.blocked[r] > 0 ? $"{PhaseNames[phase]}, <color=#ff6b6b>{fr.blocked[r]} adımdır ilerleyemiyor</color>"
                     : PhaseNames[phase];

        int left = fr.plan[r] >= 0 ? run.plans[fr.plan[r]].xs.Length - fr.planOffset[r] : 0;
        int station = pane.StationNumber(fr.tx[r], fr.ty[r]);
        string target = phase == 1 ? $"raf ({fr.tx[r]}, {fr.ty[r]})"
                      : phase == 2 ? $"masa {station}"
                      : "park yeri";
        if (phase != 0) target += left > 0 ? $", planlanan rotada {left} adım" : ", rota yok";

        string task = "siparişi yok";
        if (fr.order[r] >= 0)
        {
            var o = pane.Order(fr.order[r]);
            task = $"sipariş #{fr.order[r]}" + (o != null ? $", {Step - o.arrival} adım önce geldi" : "");
        }

        int dx = fr.nx[r] - fr.xs[r], dy = fr.ny[r] - fr.ys[r];
        string action = broken ? "hareket edemiyor"
                      : dx > 0 ? "sağa ilerliyor" : dx < 0 ? "sola ilerliyor"
                      : dy < 0 ? "yukarı ilerliyor" : dy > 0 ? "aşağı ilerliyor"
                      : phase == 0 ? "bekliyor"
                      : fr.blocked[r] > 0 ? "önü kapalı olduğu için bekliyor"
                      : "planı gereği bir adım bekliyor";

        var lines = new List<(string, GUIStyle)>
        {
            ($"<color=#{Hex(PolicyColors[pane.policy % PolicyColors.Length])}>●</color> Robot {r}", title),
            (Row("durum", state), text),
            (Row("hedef", target), text),
            (Row("görev", task), text),
            (Row("eylem", action), text),
            ("<b>Karar bilgisi</b>", small),
        };
        if (fr.next[r] >= 0) lines.Insert(4, (Row("sıradaki iş", $"sipariş #{fr.next[r]}"), text));
        foreach (var why in Reasons(pane, fr, r, phase)) lines.Add((why, small));

        float inner = CardWidth - card.padding.horizontal;
        float height = card.padding.vertical;
        foreach (var (t, st) in lines) height += st.CalcHeight(new GUIContent(t), inner) + 4;

        GUILayout.BeginArea(new Rect(x + 10, TopBar + PaneHeader + 10, CardWidth, height), card);
        foreach (var (t, st) in lines)
        {
            GUILayout.Label(t, st);
            GUILayout.Space(4);
        }
        GUILayout.EndArea();
    }

    static string Row(string name, string value) => $"<color=#8f96a0>{name}</color>   {value}";

    // Robotun siparişi nasıl aldığı, masanın nasıl seçildiği ve planlama sırası
    IEnumerable<string> Reasons(ReplayPane pane, ReplayFrame fr, int r, int phase)
    {
        var run = pane.run;
        if (fr.order[r] >= 0)
        {
            if (run.assignment == "auction" && fr.bid[r] >= 0)
                yield return Row("atama", $"açık artırma, teklif {fr.bid[r]} adım");
            else if (run.assignment == "auction")
                yield return Row("atama", "açık artırma");
            else
                yield return Row("atama", "en yakın boş robot");

            var note = pane.Note(fr.order[r]);
            if (run.stationMode == "order")
                yield return Row("masa", "siparişle rastgele belirlendi");
            else if (phase == 1 || note == null)
                yield return Row("masa", "ürün alınınca seçilecek");
            else if (note.scores == null || note.scores.Length == 0)
                yield return Row("masa", $"masa {note.chosen + 1}");
            else if (run.stationMode == "rule")
                yield return Row("masa puanı", $"{Scores(note)}   (mesafe + {run.alpha:0.#} × önündeki robot)");
            else
                yield return Row("tahmini süre", $"{Scores(note)} adım");
        }

        int rank = fr.rank[r];
        switch (run.priorityMode)
        {
            case "none":
                yield return Row("planlama sırası", "yok, yol tek başına bulunur");
                break;
            case "random" when rank >= 0:
                yield return Row("planlama sırası", $"{rank + 1} / {run.robots}, rastgele");
                break;
            case "rule" when rank >= 0:
                yield return Row("planlama sırası", $"{rank + 1} / {run.robots}, ürün taşıyan önce");
                break;
            case "learned" when rank >= 0:
                yield return Row("planlama sırası", $"{rank + 1} / {run.robots}, öğrenilmiş puan");
                break;
        }
    }

    static string Scores(StationNote note)
    {
        var parts = new string[note.scores.Length];
        for (int k = 0; k < parts.Length; k++)
            parts[k] = k == note.chosen ? $"<color=#ffffff><b>{note.scores[k]:0}</b></color>" : note.scores[k].ToString("0");
        return string.Join(" · ", parts);
    }

    void DrawBottom(float w, float h)
    {
        float y = h - BottomBar;
        GUI.Box(new Rect(0, y, w, BottomBar), GUIContent.none, bar);
        if (GUI.Button(new Rect(14, y + 12, 40, 32), "|◀", button)) ResetRun();
        if (GUI.Button(new Rect(58, y + 12, 44, 32), playing ? "❚❚" : "▶", button)) TogglePlay();
        if (GUI.Button(new Rect(106, y + 12, 40, 32), "▶|", button)) StepForward();

        for (int i = 0; i < Speeds.Length; i++)
        {
            bool on = Mathf.Approximately(speed, Speeds[i]);
            if (GUI.Button(new Rect(160 + i * 44, y + 12, 40, 32), on ? $"<b>{Speeds[i]}×</b>" : $"{Speeds[i]}×", button))
                speed = Speeds[i];
        }

        float bx = 394, bw = w - bx - 250;
        var slider = new Rect(bx, y + 20, bw, 16);
        GUI.DrawTexture(new Rect(bx, y + 25, bw, 6), track);
        GUI.DrawTexture(new Rect(bx, y + 25, bw * Info.warmup / LastFrame, 6), warmTex);
        foreach (var e in Info.events)
            GUI.DrawTexture(new Rect(bx + bw * e.start / LastFrame, y + 25, bw * e.duration / LastFrame, 6), eventTex);
        float t = GUI.HorizontalSlider(slider, time, 0f, LastFrame);
        if (!Mathf.Approximately(t, time)) Seek(t);

        GUI.Label(new Rect(w - 236, y + 18, 100, 24), $"Adım <b>{Step}</b>", text);
        bool heat = GUI.Toggle(new Rect(w - 136, y + 18, 130, 24), showHeat, " Isı haritası");
        if (heat != showHeat) { showHeat = heat; Redraw(); }
    }

    // Ekranı karartır. Kartın dışına tıklanırsa true döner. Kartın içindeki tıklamalar kartın butonlarına kalır.
    bool Dim(float w, float h, Rect cardRect)
    {
        GUI.DrawTexture(new Rect(0, 0, w, h), overlay.normal.background);
        var e = Event.current;
        if (e.type != EventType.MouseDown || cardRect.Contains(e.mousePosition)) return false;
        e.Use();
        return true;
    }

    void DrawMenu(float w, float h)
    {
        var area = new Rect(14, TopBar, 520, 62 * index.scenarios.Length + 20);
        if (Dim(w, h, area)) { menuOpen = false; return; }
        GUILayout.BeginArea(area, card);
        for (int s = 0; s < index.scenarios.Length; s++)
        {
            var sc = index.scenarios[s];
            if (GUILayout.Button($"<b>{sc.title}</b>\n<size=12>{sc.about}</size>", button, GUILayout.Height(54)))
            {
                menuOpen = false;
                ShowScenario(s);
            }
        }
        GUILayout.EndArea();
    }

    // Koşu sonu özeti. Bütün yöntemlerin son adımdaki değerleri yan yana verilir, sütunun en iyi değeri yeşil yazılır.
    void DrawSummary(float w, float h)
    {
        int n = index.policies.Length;
        float cw = 920, ch = 196 + 30 * n;
        var area = new Rect((w - cw) / 2f, (h - ch) / 2f, cw, ch);
        if (Dim(w, h, area)) { summaryOpen = false; return; }
        GUI.Box(area, GUIContent.none, card);
        float x0 = area.x + 20, y = area.y + 16;

        GUI.Label(new Rect(x0, y, cw - 40, 26), $"Koşu sonu özeti · {Info.title}", title);
        y += 30;
        string layout = Info.layout == "movingai" ? "MovingAI deposu"
                      : Info.layout == "low" ? "düşük raf yoğunluklu depo"
                      : Info.layout == "high" ? "yüksek raf yoğunluklu depo" : "orta raf yoğunluklu depo";
        GUI.Label(new Rect(x0, y, cw - 40, 40),
            $"{layout}, {Info.robots} robot, adım başına {Info.rate:0.##} sipariş, seed {Info.seed}. " +
            $"Değerler ısınmadan sonraki {LastFrame - Info.warmup} adımın sonucudur.", small);
        y += 44;

        string[] heads = { "yöntem", "teslim", "throughput", "teslim süresi", "bekleme", "çakışma", "yol", "kilitlendi" };
        float[] widths = { 250, 80, 90, 110, 80, 80, 80, 90 };
        float hx = x0;
        for (int c = 0; c < heads.Length; c++)
        {
            GUI.Label(new Rect(hx, y, widths[c], 20), heads[c], c == 0 ? small : smallRight);
            hx += widths[c];
        }
        y += 24;

        int last = LastFrame;
        var cols = new float[6][];
        for (int c = 0; c < 6; c++) cols[c] = new float[n];
        for (int p = 0; p < n; p++)
        {
            var s = Info.series[p];
            cols[0][p] = s.completed[last];
            cols[1][p] = s.throughput[last];
            cols[2][p] = s.meanTime[last];
            cols[3][p] = s.waitPerOrder[last];
            cols[4][p] = s.conflicts[last];
            cols[5][p] = s.distance[last];
        }
        // yolda iyi ya da kötü yön yok: sıkışan robot az yol gider, o yüzden bu sütun vurgulanmaz
        bool?[] higherBetter = { true, true, false, false, false, null };
        string[] formats = { "0", "0.0", "0", "0.0", "0", "0" };

        for (int p = 0; p < n; p++)
        {
            var pol = index.policies[p];
            float cx = x0;
            bool shown = panes[0].policy == p || panes[1].policy == p;
            GUI.Label(new Rect(cx, y, widths[0], 24),
                $"<color=#{Hex(PolicyColors[p % PolicyColors.Length])}>●</color> {(shown ? "<b>" : "")}{pol.label} {pol.name}{(shown ? "</b>" : "")}", text);
            cx += widths[0];
            for (int c = 0; c < 6; c++)
            {
                bool isBest = false;
                if (higherBetter[c] is bool up)
                {
                    float best = cols[c][0];
                    for (int q = 1; q < n; q++) best = up ? Mathf.Max(best, cols[c][q]) : Mathf.Min(best, cols[c][q]);
                    isBest = Mathf.Approximately(cols[c][p], best);
                }
                GUI.Label(new Rect(cx, y, widths[c + 1], 24), cols[c][p].ToString(formats[c]), isBest ? cellBest : cell);
                cx += widths[c + 1];
            }
            GUI.Label(new Rect(cx, y, widths[7], 24), Info.series[p].deadlocked == 1 ? "<color=#ff6b6b>evet</color>" : "hayır", cell);
            y += 30;
        }

        y += 6;
        GUI.Label(new Rect(x0, y, cw - 40, 40),
            "Teslim süresi siparişin gelişinden teslimine geçen ortalama adımdır. Bekleme, sipariş taşıyan robotun yerinde beklediği adımların sipariş başına ortalamasıdır. " +
            "Yol robot başına gidilen adımdır. Kilitlenme, iş varken son 200 adımda hiç teslimat yapılmamasıdır.", small);
        y += 46;
        if (GUI.Button(new Rect(area.xMax - 260, y, 130, 32), "Baştan oynat", button)) { summaryOpen = false; ResetRun(); playing = true; }
        if (GUI.Button(new Rect(area.xMax - 120, y, 100, 32), "Kapat", button)) summaryOpen = false;
    }

    void DrawHelp(float w, float h)
    {
        var area = new Rect(w / 2 - 350, 70, 700, 470);
        if (Dim(w, h, area)) { helpOpen = false; return; }
        GUILayout.BeginArea(area, card);
        GUILayout.Label("Yardım", title);
        GUILayout.Space(6);
        GUILayout.Label("İki harita aynı siparişleri iki farklı yöntemle oynatır. Yöntem, haritaların üstündeki oklarla değiştirilir. " +
                        "Senaryo sol üstteki menüden seçilir. Senaryolar configs/export_replay.yaml dosyasında tanımlıdır.", text);
        GUILayout.Space(8);
        foreach (var p in index.policies)
        {
            GUILayout.Label($"<b>{p.label} · {p.name}</b>  {p.about}", text);
            GUILayout.Space(3);
        }
        GUILayout.Space(10);
        GUILayout.Label(
            Dot("●", ReplayPane.Moving, "ürün taşıyan robot") + Dot("○", ReplayPane.Moving, "boş robot")
            + Dot("●", ReplayPane.Stuck, "ilerleyemeyen robot") + Dot("✕", ReplayPane.Failed, "arızalı robot") + "\n"
            + Dot("◆", ReplayPane.OrderColor, "kimseye verilmemiş sipariş") + Dot("■", ReplayPane.Closed, "kapalı koridor") + "\n"
            + Dot("■", ReplayPane.Shelf, "raf") + Dot("■", ReplayPane.Station, "paketleme masası (numaralı)") + Dot("■", ReplayPane.ParkMark, "park yeri"),
            text);
        GUILayout.Space(10);
        GUILayout.Label("İlk 200 adım ısınmadır, sayılara katılmaz. Isı haritası son 100 adımda robotların en çok beklediği yerleri boyar. " +
                        $"1× hızda saniyede {StepsPerSecond:0} adım oynatılır. Koşu bitince ya da Σ butonuna basılınca bütün yöntemlerin özeti açılır.", text);
        GUILayout.Space(10);
        GUILayout.Label("Boşluk oynat / duraklat · ← → tek adım · R başa al · tekerlek yakınlaştır · sürükle kaydır · " +
                        "robota tıkla rota ve karar bilgisi · H ısı haritası · Esc kapat", small);
        GUILayout.EndArea();
    }

    static string Dot(string symbol, Color c, string label) => $"<color=#{Hex(c)}>{symbol}</color> {label}     ";
}
