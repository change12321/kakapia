using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Kakapia;

/// <summary>
/// 截图工具条的顺序、隐藏项、以及每个工具组的主按钮，全部存在本机。
/// 设置页「工具栏」改的就是这份数据，截图窗口按它排按钮。
/// </summary>
internal static class ToolbarLayout
{
    internal enum Area { Main, More, Available }

    internal sealed record Slot(string Id, string Name, int Glyph, bool Mdl2, int Group);

    /// <summary>Group 只用来决定分隔线位置：0 标注 / 1 编辑 / 2 采集 / 3 收尾。</summary>
    internal static readonly Slot[] Catalog =
    [
        new("rect", "矩形", 0xe613, false, 0),
        new("pen", "画笔", 0xe603, false, 0),
        new("arrow", "箭头", 0xe62a, false, 0),
        new("text", "文字", 0xe611, false, 0),
        new("number", "序号", 0xe620, false, 0),
        new("mosaic", "马赛克", 0xe60f, false, 0),
        new("eraser", "橡皮", 0xe608, false, 0),
        new("undo", "撤销", 0xe7a7, true, 1),
        new("redo", "重做", 0xe7a6, true, 1),
        new("delete", "删除", 0xe74d, true, 1),
        new("scroll", "长截图", 0xe61a, false, 2),
        new("pin", "贴图", 0xe617, false, 2),
        new("record", "录屏", 0xe7a6, false, 2),
        new("recognize", "识别", 0xe9ce, false, 2),
        new("table", "表格", 0xe80a, true, 2),
        new("colorPicker", "取色器", 0xef3c, true, 2),
        new("qr", "二维码", 0xed14, true, 2),
        new("translate", "翻译", 0xe6ba, false, 2),
        new("delay", "延时截图", 0xe916, true, 2),
        new("lastRegion", "上次选区", 0xe7a7, true, 2),
        new("editMaterial", "编辑图片", 0xe70f, true, 2),
        new("spotlight", "聚光灯", 0xe781, true, 0),
        new("cutStrip", "剪掉中段", 0xe8c6, true, 1),
        new("redact", "隐私打码", 0xe72e, true, 2),
        new("pinOptions", "贴图控制", 0xe718, true, 2),
        new("trimVideo", "裁剪录屏", 0xe78a, true, 2),
        new("multiCapture", "多区域", 0xe8fd, true, 2),
        new("circleCapture", "圆形截图", 0xea3a, true, 2),
        new("polygonCapture", "多边形", 0xe80a, true, 2),
        new("polylineCapture", "折线截图", 0xe72d, true, 2),
        new("freeCapture", "自由截图", 0xe70f, true, 2),
        new("markProject", "可编辑项目", 0xe8a5, true, 3),
        new("saveAs", "另存为", 0xe792, true, 3),
        new("copyImage", "复制为图片", 0xe8c8, true, 3),
        new("regionOptions", "选区设置", 0xe713, true, 3),
        new("clearMarks", "清空标注", 0xe74d, true, 1),
        new("measure", "测量", 0xe8ef, true, 1),
        new("measureScale", "比例尺", 0xe9d2, true, 1),
        new("pixelZoom", "放大镜", 0xe721, true, 1),
        new("editOverlay", "编辑译文", 0xe70f, true, 1),
        new("arrangeMarks", "排列标注", 0xe8e4, true, 1),
        new("more", "更多", 0xe65c, false, 2),
        new("copy", "复制", 0xe607, false, 3),
        new("save", "保存", 0xe61d, false, 3),
        new("cancel", "取消", 0xe62e, false, 3)
    ];

    private static readonly string FilePath = Path.Combine(UserData.Root, "toolbar.json");

    private static readonly string[] MainSlots =
        ["rect", "pen", "arrow", "text", "undo", "delete", "pin", "recognize", "translate", "copy", "save", "more", "cancel"];
    private static readonly string[] MoreSlots =
        ["freeCapture", "record", "scroll", "lastRegion", "qr", "table", "mosaic", "saveAs", "copyImage", "regionOptions", "clearMarks"];
    private static readonly string[] AvailableSlots =
        ["multiCapture", "circleCapture", "polygonCapture", "polylineCapture", "editMaterial", "markProject",
         "cutStrip", "redact", "spotlight", "delay", "trimVideo", "colorPicker", "redo", "eraser", "number", "pinOptions",
         "measure", "measureScale", "pixelZoom", "editOverlay", "arrangeMarks"];
    private static State state = Read();

    private static State ApplyNewDefaults(State settings)
    {
        if (settings.Order.Count == 0 && settings.Hidden.Count == 0 && settings.Overflow.Count == 0)
        {
            settings.Order = [.. MainSlots, .. MoreSlots, .. AvailableSlots];
            settings.Overflow = [.. MoreSlots];
            settings.Hidden = [.. AvailableSlots];
        }
        else if (settings.Order.Count != 0)
        {
            foreach (string id in MoreSlots.Concat(AvailableSlots))
            {
                if (settings.Order.Contains(id) || settings.Hidden.Contains(id) || settings.Overflow.Contains(id))
                    continue;
                (MoreSlots.Contains(id) ? settings.Overflow : settings.Hidden).Add(id);
            }
        }
        return settings;
    }

    private sealed class State
    {
        public List<string> Order { get; set; } = [];
        public List<string> Hidden { get; set; } = [];
        public List<string> Overflow { get; set; } = [];
        public Dictionary<string, string> Groups { get; set; } = [];
    }

    internal static IReadOnlyList<Slot> Order => Normalized();

    internal static bool IsHidden(string id) => state.Hidden.Contains(id)
        && !(id == "more" && HasOverflow);
    internal static bool IsInMore(string id) => id != "more" && state.Overflow.Contains(id) && !IsHidden(id);
    internal static bool HasOverflow => Catalog.Any(slot => IsInMore(slot.Id));

    internal static Area Location(string id) => IsHidden(id) ? Area.Available : IsInMore(id) ? Area.More : Area.Main;

    internal static bool CanPlace(string id, Area area) =>
        Catalog.Any(slot => slot.Id == id)
        && (id != "more" || (area != Area.More && (area == Area.Main || !HasOverflow)))
        && (area != Area.Available || Location(id) != Area.Main
            || Catalog.Any(slot => slot.Id != id && Location(slot.Id) == Area.Main));

    internal static void Place(string id, Area area, string? anchor, bool after)
    {
        if (!CanPlace(id, area) || id == anchor)
            return;
        var order = Normalized().Select(slot => slot.Id).ToList();
        order.Remove(id);
        if (anchor == null)
        {
            anchor = order.LastOrDefault(item => Location(item) == area);
            after = true;
        }
        int index = anchor == null ? -1 : order.IndexOf(anchor);
        order.Insert(index < 0 ? order.Count : index + (after ? 1 : 0), id);
        state.Order = order;
        state.Hidden.RemoveAll(item => item == id);
        state.Overflow.RemoveAll(item => item == id);
        if (area == Area.More) state.Overflow.Add(id);
        if (area == Area.Available) state.Hidden.Add(id);
        Save();
    }

    internal static void SetInMore(string id, bool inMore)
    {
        if (id == "more")
            return;
        state.Overflow.Remove(id);
        if (inMore)
        {
            state.Overflow.Add(id);
            state.Hidden.Remove(id);
        }
        Save();
    }


    /// <summary>按当前顺序（含隐藏项）给出列表，设置页要用完整的一份。</summary>
    internal static List<Slot> Normalized()
    {
        var result = new List<Slot>();
        foreach (string id in state.Order)
        {
            var slot = Catalog.FirstOrDefault(entry => entry.Id == id);
            if (slot != null && result.All(entry => entry.Id != id))
                result.Add(slot);
        }
        foreach (var slot in Catalog)
        {
            if (result.Any(entry => entry.Id == slot.Id))
                continue;
            // 升级时把新增识别工具放在翻译前，保留其余工具的用户顺序。
            int translateIndex = slot.Id is "table" or "colorPicker" or "qr"
                ? result.FindIndex(entry => entry.Id == "translate") : -1;
            if (translateIndex < 0)
                result.Add(slot);
            else
                result.Insert(translateIndex, slot);
        }
        return result;
    }

    /// <summary>拖到指定位置：先把这一项摘出来再插进去，其它项自动顺延。</summary>
    internal static void MoveTo(string id, int target)
    {
        var order = Normalized().Select(slot => slot.Id).ToList();
        int index = order.IndexOf(id);
        if (index < 0)
            return;
        target = Math.Clamp(target, 0, order.Count - 1);
        if (target == index)
            return;
        order.RemoveAt(index);
        order.Insert(target, id);
        state.Order = order;
        Save();
    }

    internal static void SetHidden(string id, bool hidden)
    {
        state.Hidden.RemoveAll(entry => entry == id);
        state.Overflow.Remove(id);
        if (hidden)
            state.Hidden.Add(id);
        // 至少留一个可见按钮，否则工具条会空掉。
        if (Normalized().All(slot => state.Hidden.Contains(slot.Id)))
            state.Hidden.Remove(id);
        Save();
    }

    internal static void Reset()
    {
        state = ApplyNewDefaults(new State());
        Save();
    }

    internal static string? Preferred(string group) =>
        state.Groups.TryGetValue(group, out string? name) ? name : null;

    internal static void RememberPreferred(string group, string tool)
    {
        state.Groups[group] = tool;
        Save();
    }

    internal static byte[] ExportLayout() => JsonSerializer.SerializeToUtf8Bytes(state);
    internal static void ImportLayout(byte[] bytes)
    {
        if (!ValidBackup(bytes)) throw new InvalidDataException("工具栏配置无效");
        state = ApplyNewDefaults(JsonSerializer.Deserialize<State>(bytes)!);
        Save();
    }
    internal static bool ValidBackup(byte[] bytes) =>
        JsonSerializer.Deserialize<State>(bytes) is { Order: not null, Hidden: not null, Overflow: not null, Groups: not null };

    private static State Read()
    {
        try
        {
            if (!File.Exists(FilePath))
                return ApplyNewDefaults(new State());
            var stored = JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath));
            return ApplyNewDefaults(stored ?? new State());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return ApplyNewDefaults(new State());
        }
    }

    private static void Save()
    {
        string directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $"toolbar-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (File.Exists(temporary))
            {
                try { File.Delete(temporary); } catch (IOException) { }
            }
        }
    }
}
