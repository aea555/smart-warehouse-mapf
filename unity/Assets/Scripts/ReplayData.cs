using System;

// tools/export_replay.py'nin yazdığı replays/*.json dosyaları için sınıflar.
// JsonUtility iç içe dizi okuyamıyor, o yüzden konumlar ayrı xs/ys dizileri.

[Serializable]
public class ReplayFrame
{
    public int[] xs;
    public int[] ys;
    public int[] nx;         // bir sonraki adımda gitmek istediği hücre
    public int[] ny;
    public int[] tx;         // şu anki hedef (raf, masa ya da park)
    public int[] ty;
    public int[] plan;       // ReplayRun.plans içindeki plan, yoksa -1
    public int[] planOffset; // planın kaçıncı hücresinde
    public int[] order;      // ilgili sipariş, yoksa -1
    public int[] next;       // açık artırmada kazanılmış sıradaki sipariş, yoksa -1
    public int[] bid;        // mevcut siparişi açık artırmada kazandığı teklif (adım), yoksa -1
    public int[] rank;       // WHCA*'ta son toplu planlamadaki sırası (0 ilk), yoksa -1
    public int[] phase;      // 0 boşta, 1 toplamaya gidiyor, 2 teslimata gidiyor, 3 parka dönüyor
    public int[] blocked;    // art arda ilerleyemediği adım sayısı
    public int[] failed;     // bu adımda arızalı robotlar
    public CellXY[] closed;  // geçici kapalı hücreler (koridor kapanması)
    public CellXY[] openPicks;
    public int arrived;
    public int open;
    public int completed;
    public int conflicts;
}

[Serializable]
public class ReplayPlan
{
    public int[] xs;
    public int[] ys;
}

[Serializable]
public class ReplayOrder
{
    public int id;
    public int arrival;
    public CellXY pick;
    public CellXY drop;
}

// Bir siparişte hangi masanın seçildiği ve masaların puanı (küçük olan iyi)
[Serializable]
public class StationNote
{
    public int order;
    public int chosen;       // drops dizisindeki sırası
    public float[] scores;
}

[Serializable]
public class ReplayRun
{
    public string scenario;
    public string label;
    public string policyId;
    public string policy;
    public string density;
    public int robots;
    public float rate;
    public int seed;
    public int warmup;       // bu adıma kadar ölçüm yok
    public int width;
    public int height;
    public CellXY[] shelves;
    public CellXY[] walls;
    public CellXY[] stations;
    public CellXY[] drops;   // masaların önündeki teslimat hücreleri, masa numarası bu sıraya göre
    public CellXY[] parks;
    public int ordersArrived;
    public ReplayOrder[] orders;
    public string assignment;    // "greedy" ya da "auction"
    public string stationMode;   // "order" (siparişle gelir), "rule" ya da "learned"
    public float alpha;          // kural tabanlı masa seçimindeki sıra katsayısı
    public string priorityMode;  // "none", "random", "rule" ya da "learned"
    public StationNote[] stationNotes;
    public ReplayPlan[] plans;
    public ReplayFrame[] frames;
}

// index.json'daki senaryolar ve politikaların adım adım metrikleri

[Serializable]
public class ReplayEvent
{
    public string kind;      // "block" ya da "fail"
    public int start;
    public int duration;
    public int count;        // arızalanan robot sayısı
}

[Serializable]
public class PolicySeries
{
    public string policy;
    public int[] completed;  // ısınmadan sonra biten sipariş
    public float[] meanTime; // ortalama tamamlanma süresi
    public int[] open;       // bekleyen sipariş
    public int[] stuck;      // ilerleyemeyen robot
    public float[] throughput;    // 100 adımda tamamlanan sipariş
    public float[] waitPerOrder;  // tamamlanan sipariş başına bekleme adımı
    public int[] conflicts;       // tespit edilen çakışma
    public float[] distance;      // robot başına gidilen yol (adım)
    public int deadlocked;        // simülasyon tıkanmış hâlde bittiyse 1
}

[Serializable]
public class ScenarioInfo
{
    public string id;
    public string title;
    public string about;
    public string layout;
    public int robots;
    public float rate;
    public int seed;
    public int warmup;
    public ReplayEvent[] events;
    public PolicySeries[] series;
}

[Serializable]
public class PolicyInfo
{
    public string id;
    public string label;     // arayüzde görünen ad
    public string name;
    public string about;
}

[Serializable]
public class ReplayIndex
{
    public PolicyInfo[] policies;
    public ScenarioInfo[] scenarios;
}
