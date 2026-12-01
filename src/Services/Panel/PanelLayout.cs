using System.Text.Json.Serialization;

namespace PulsePC.Services;

/// <summary>Плитка панели телефона. Тип и размер — из таблицы PanelLayouts.Sizes, действие кнопки — как у пульта (RemoteDo).</summary>
public sealed class PanelTile
{
    public string Id { get; set; } = "";
    /// <summary>fps, gpu, cpu, ram, net, disk, button, folder, vol, mic, output, now, tasks, obs.live, obs.rec, obs.scenes, obs.audio, clock, weather, touchpad, files.</summary>
    public string Type { get; set; } = "";
    /// <summary>Клетка сетки слева-сверху и размер в клетках.</summary>
    public int X { get; set; }
    public int Y { get; set; }
    public int W { get; set; } = 1;
    public int H { get; set; } = 1;
    /// <summary>Действие — только у плитки «button» (и у «folder»: список кнопок хранится в Opt не нужен, папка открывает страницу).</summary>
    public RemoteDo Do { get; set; }
    /// <summary>Настройки плитки: подпись, цвет, значок, программа громкости, город погоды… Короткие строки.</summary>
    public Dictionary<string, string> Opt { get; set; } = new();
    /// <summary>
    /// Программа кнопки пропала с компьютера. Считается при каждой отдаче (PanelLayouts.Mark); телефону и редактору уходит
    /// только true («missing»: true), в файл раскладки не пишется и из файла и правок не читается (PanelLayouts.Json).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Missing { get; set; }
    /// <summary>
    /// Только у плитки в списке Landscape: человек сам поставил её в горизонтальной раскладке («lPinned»: true) —
    /// её место там не пересобирается из вертикальной. Без отметки место ставит программа (PanelLayouts.Sync).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool LPinned { get; set; }
}

/// <summary>
/// Страница: один набор плиток на оба поворота. Portrait — плитки с местами в вертикальной сетке (главная раскладка),
/// Landscape — те же плитки (те же номера, вид, размер и настройки) с местами в горизонтальной. Добавить, убрать,
/// поменять программу или размер — сразу в обоих; места в горизонтальной ставит программа, кроме плиток, переставленных
/// в горизонтальной вручную (LPinned). Landscape отдаётся телефону готовым, править его в обход PanelLayouts нельзя.
/// </summary>
public sealed class PanelPage
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Игра, при которой панель сама открывает эту страницу (пусто — обычная).</summary>
    public string Game { get; set; } = "";
    public List<PanelTile> Portrait { get; set; } = new();
    public List<PanelTile> Landscape { get; set; } = new();
    /// <summary>
    /// Горизонтальная раскладка целиком собрана из вертикальной: ни одна плитка не переставлена в ней вручную.
    /// Считает программа; в page.update true значит «Собрать из вертикальной» (снять все ручные места).
    /// </summary>
    public bool LandscapeAuto { get; set; } = true;
}

/// <summary>Раскладка одного телефона. Rev растёт при каждой правке: устаревшая правка получает отказ «stale».</summary>
public sealed class PhoneLayout
{
    /// <summary>4 — один набор плиток на оба поворота (до 4 списки поворотов были независимы; перевод — PanelLayouts.Normalize).</summary>
    public int V { get; set; } = PanelLayouts.Version;
    public long Rev { get; set; }
    /// <summary>Столбцов в вертикальной сетке (в горизонтальной вдвое больше).</summary>
    public int Cols { get; set; } = 3;
    public List<PanelPage> Pages { get; set; } = new();
}

/// <summary>Одна правка раскладки с телефона или из редактора.</summary>
public sealed class PanelOp
{
    /// <summary>tile.add, tile.update, tile.move, tile.remove, page.add, page.update, page.remove, page.move.</summary>
    public string Op { get; set; } = "";
    /// <summary>Номер страницы (для page.* можно взять из PageData.Id).</summary>
    public string Page { get; set; } = "";
    /// <summary>
    /// В каком повороте сделана правка: "p" — вертикально, "l" — горизонтально. Координаты плитки — в сетке этого поворота;
    /// набор плиток, их содержимое и размер общие для обоих.
    /// </summary>
    public string Orient { get; set; } = "p";
    public PanelTile Tile { get; set; }
    public PanelPage PageData { get; set; }
    /// <summary>Место страницы (page.add, page.move); меньше нуля при добавлении — в конец.</summary>
    public int Index { get; set; } = -1;
}
