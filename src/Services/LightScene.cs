using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PulsePC.Services;

/// <summary>
/// Сцена предпросмотра подсветки: 3D-корпус на столе, отрендеренный по слоям (promo\lighting-scene). Слой p00…p15 — свет одной
/// шестнадцатой колец и лент платы, p16 — мышь, p17 — гарнитура, base — сцена без подсветки. Свет складывается: каждый слой
/// красится своим цветом, сумма переводится в картинку (кривая ACES). Только для показа — в устройства ничего не отправляется.
/// Слои хранятся байтами (10 МБ в памяти), на кадр для каждого слоя строится таблица из 256 цветов, три канала которой лежат
/// в одном числе: сложение сразу трёх каналов — одно сложение.
/// </summary>
public static class LightScene
{
    public const int W = 1080, H = 516, Rings = 16, Mouse = 16, Headset = 17, Count = 18;
    // Как закодированы слои (pack2.py): яркость^(1/2.6), 255 = MaxLight у света и MaxBase у сцены без подсветки.
    private const double Gamma = 2.6, MaxLight = 4.0, MaxBase = 0.2, LightGain = 4.2, BaseGain = 2.4;
    // Число с фиксированной точкой: 1.0 = 8192, поле 21 бит на канал.
    private const int One = 8192, Field = (1 << 21) - 1;

    private static byte[][] layers;
    private static ulong[] baseSum;
    private static byte[] tone;
    private static readonly object gate = new();

    public static bool Ready => Volatile.Read(ref baseSum) != null;

    /// <summary>Прочитать слои из программы. Один раз, вызывать в фоне (~0,2 с).</summary>
    public static void Load()
    {
        lock (gate)
        {
            if (baseSum != null) return;
            var l = new byte[Count][];
            Parallel.For(0, Count, i => l[i] = Pixels($"p{i:00}.jpg", PixelFormats.Gray8, 1));
            var b = Pixels("base.jpg", PixelFormats.Bgr24, 3);
            var lin = Decode(MaxBase * BaseGain);
            var sum = new ulong[W * H];
            for (int i = 0; i < sum.Length; i++) sum[i] = Pack(lin[b[i * 3 + 2]], lin[b[i * 3 + 1]], lin[b[i * 3]]);
            tone = Tone();
            layers = l;
            Volatile.Write(ref baseSum, sum);
        }
    }

    /// <summary>Раздел закрыт: слои (17 МБ) больше не нужны, при возвращении прочитаются снова.</summary>
    public static void Unload()
    {
        lock (gate) { Volatile.Write(ref baseSum, null); layers = null; tone = null; }
    }

    private static byte[] Pixels(string file, PixelFormat format, int bytes)
    {
        var info = Application.GetResourceStream(new Uri($"pack://application:,,,/PulsePC;component/Assets/scene/{file}"))
                   ?? throw new FileNotFoundException(file);
        using var s = info.Stream;
        BitmapSource src = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        if (src.PixelWidth != W || src.PixelHeight != H) throw new InvalidDataException(file);
        if (src.Format != format) src = new FormatConvertedBitmap(src, format, null, 0);
        var px = new byte[W * H * bytes];
        src.CopyPixels(px, W * bytes, 0);
        return px;
    }

    private static double[] Decode(double max) => Enumerable.Range(0, 256).Select(i => Math.Pow(i / 255.0, Gamma) * max).ToArray();

    private static ulong Pack(double r, double g, double b)
    {
        static ulong F(double v) => (ulong)Math.Clamp((long)(v * One + 0.5), 0, 140000);
        return F(r) << 42 | F(g) << 21 | F(b);
    }

    /// <summary>Сумма света (шаг 1/1024, до 16) → яркость 0…255 с четырьмя битами запаса под зерно.</summary>
    private static byte[] Tone()
    {
        // Два байта на значение: старший — уровень, младший — доля (для зерна, чтобы в тенях не было полос).
        var t = new byte[16385 * 2];
        for (int i = 0; i <= 16384; i++)
        {
            double x = i / 1024.0;
            x = x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14);
            double v = Math.Pow(Math.Clamp(x, 0, 1), 1 / 2.2) * 255;
            int level = Math.Min(255, (int)v);
            t[i * 2] = (byte)level;
            t[i * 2 + 1] = (byte)Math.Min(255, (v - level) * 256);
        }
        return t;
    }

    /// <summary>Цвет света: 0…255 и яркость 0…1 → линейный.</summary>
    public static (double R, double G, double B) Linear(Color c, double k) => (Math.Pow(c.R / 255.0, 2.2) * k, Math.Pow(c.G / 255.0, 2.2) * k, Math.Pow(c.B / 255.0, 2.2) * k);

    /// <summary>Собрать кадр Bgr32 (W×H×4 байт) по цветам слоёв. Можно в любом потоке.</summary>
    public static void Render((double R, double G, double B)[] light, byte[] bgr)
    {
        var lay = layers;
        var bs = baseSum;
        var tm = tone;
        if (bs == null || lay == null || tm == null) return;
        var lin = Decode(MaxLight * LightGain);
        var use = Enumerable.Range(0, Count).Where(i => light[i].R + light[i].G + light[i].B > 0.0005).ToArray();
        var px = use.Select(i => lay[i]).ToArray();
        var luts = use.Select(i => { var c = light[i]; return lin.Select(v => Pack(v * c.R, v * c.G, v * c.B)).ToArray(); }).ToArray();
        int n = use.Length;
        Parallel.For(0, H, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) }, y =>
        {
            Span<ulong> row = stackalloc ulong[W];
            bs.AsSpan(y * W, W).CopyTo(row);
            for (int k = 0; k < n; k++)
            {
                var lut = luts[k];
                var p = px[k].AsSpan(y * W, W);
                for (int x = 0; x < W; x++) row[x] += lut[p[x]];
            }
            int o = y * W * 4;
            uint seed = (uint)y * 2654435761u + 12345u;
            for (int x = 0; x < W; x++, o += 4)
            {
                ulong s = row[x];
                int r = (int)(s >> 42 & Field), g = (int)(s >> 21 & Field), b = (int)(s & Field);
                // Очень яркое светлеет к белому, как в камере.
                int m = Math.Max(r, Math.Max(g, b)) - (int)(2.5 * One);
                if (m > 0) { m /= 10; r += m; g += m; b += m; }
                seed = seed * 1664525u + 1013904223u;
                int grain = (int)(seed >> 24);
                bgr[o] = Level(tm, b, grain); bgr[o + 1] = Level(tm, g, grain); bgr[o + 2] = Level(tm, r, grain); bgr[o + 3] = 255;
            }
        });
    }

    private static byte Level(byte[] tm, int v, int grain)
    {
        int i = Math.Min(v >> 3, 16384) * 2;
        int level = tm[i];
        return (byte)(tm[i + 1] > grain && level < 255 ? level + 1 : level);
    }

    /// <summary>Самопроверка: слои читаются, без света сцена тёмная, красный свет красит красным, слои складываются; время кадра.</summary>
    public static string SelfTest()
    {
        var fails = new List<string>();
        void Check(string what, bool ok) { if (!ok) fails.Add(what); }
        var sb = new StringBuilder();
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Load();
            sb.AppendLine($"  слои прочитаны за {sw.ElapsedMilliseconds} мс");
            var buf = new byte[W * H * 4];
            (double, double, double) Sum(params int[] on)
            {
                var l = new (double R, double G, double B)[Count];
                foreach (int i in on) l[i] = (1, 0, 0);
                Render(l, buf);
                double r = 0, g = 0, b = 0;
                for (int i = 0; i < buf.Length; i += 4) { b += buf[i]; g += buf[i + 1]; r += buf[i + 2]; }
                double n = W * H;
                return (r / n, g / n, b / n);
            }
            var (r0, g0, b0) = Sum();
            var (r1, g1, _) = Sum(Enumerable.Range(0, Rings).ToArray());
            var (r2, _, _) = Sum(0);
            var (r3, _, _) = Sum(Mouse);
            var (r4, _, _) = Sum(Headset);
            Check($"без света сцена тёмная, но видна ({r0:0.0} {g0:0.0} {b0:0.0})", r0 is > 3 and < 60 && b0 is > 3 and < 60);
            Check($"красный свет платы красит красным ({r0:0.0} → {r1:0.0}, зелёный {g0:0.0} → {g1:0.0})", r1 > r0 + 8 && r1 - r0 > (g1 - g0) * 2);
            Check($"один сегмент светит слабее всех ({r2:0.0})", r2 > r0 + 0.2 && r2 < r1);
            Check($"мышь и гарнитура светят ({r3:0.0}, {r4:0.0})", r3 > r0 + 0.05 && r4 > r0 + 0.05);
            // Сумма трёх каналов в одном числе не переполняется: все слои на полную белым.
            var white = Enumerable.Repeat((1.0, 1.0, 1.0), Count).ToArray();
            ulong worst = 0;
            var lin = Decode(MaxLight * LightGain);
            for (int i = 0; i < W * H; i++) { ulong v = baseSum[i] & Field; for (int k = 0; k < Count; k++) v += Pack(0, 0, lin[layers[k][i]]); worst = Math.Max(worst, v); }
            Check($"запас канала при полном белом ({worst * 100 / Field} %)", worst < Field);
            sw.Restart();
            for (int i = 0; i < 20; i++) Render(white, buf);
            sb.AppendLine($"  кадр {sw.Elapsed.TotalMilliseconds / 20:0.0} мс (все 18 слоёв), потоков {Math.Clamp(Environment.ProcessorCount / 2, 1, 4)}");
        }
        catch (Exception ex) { fails.Add(ex.GetType().Name + ": " + ex.Message); }
        return (fails.Count == 0 ? "OK (5 проверок)" : "FAIL: " + string.Join("; ", fails)) + Environment.NewLine + sb;
    }
}
