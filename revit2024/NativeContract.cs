using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace BimBatch2024;

public sealed class NativePlan
{
    public string PlanId { get; set; }
    public List<NativeStep> Steps { get; set; }
}

public sealed class NativeStep
{
    public string Key { get; set; }
    public string Op { get; set; }
    public string Name { get; set; }
    public string Number { get; set; }
    public string Text { get; set; }
    public string Value { get; set; }
    public string Parameter { get; set; }
    public long? LevelId { get; set; }
    public string LevelRef { get; set; }
    public long? ViewId { get; set; }
    public string ViewRef { get; set; }
    public long? HostId { get; set; }
    public string HostRef { get; set; }
    public long? ElementId { get; set; }
    public string ElementRef { get; set; }
    public long? TypeId { get; set; }
    public long? SystemTypeId { get; set; }
    public long? TopLevelId { get; set; }
    public string TopLevelRef { get; set; }
    public double? DiameterMm { get; set; }
    public double? WidthMm { get; set; }
    public double? ElevationM { get; set; }
    public double? HeightMm { get; set; }
    public double? OffsetMm { get; set; }
    public double[][] Points { get; set; }
}

internal static class NativeContract
{
    internal const int MaxSteps = 300;
    internal static readonly string[] OperationNames =
    {
        "create_level", "create_grid", "create_straight_wall", "create_floor_by_profile",
        "create_room", "create_floor_plan", "create_3d_view", "create_detail_line", "create_text_note",
        "create_door", "create_window", "create_family_instance", "create_beam", "create_sheet",
        "move_element", "set_parameter_values", "create_structural_column", "create_pipe", "create_duct"
    };

    internal static readonly string[] Queries =
    {
        "get_all_grids", "get_all_views", "get_all_rooms", "get_wall_types", "get_floor_types",
        "get_family_types", "get_view_types", "get_text_types", "get_room_boundaries", "query_parameter_info", "get_element_geometry",
        "get_mep_types", "get_project_units"
    };

    internal static NativePlan Validate(NativePlan plan)
    {
        if (plan == null || string.IsNullOrWhiteSpace(plan.PlanId) || plan.PlanId.Length > 100 ||
            plan.Steps == null || plan.Steps.Count == 0 || plan.Steps.Count > MaxSteps)
            throw new ArgumentException($"建模计划需要计划编号和 1–{MaxSteps} 个步骤。");
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            if (step == null || string.IsNullOrWhiteSpace(step.Key) || step.Key.Length > 80 ||
                keys.ContainsKey(step.Key) || !OperationNames.Contains(step.Op))
                throw new ArgumentException("步骤编号无效、重复或工具不在 2024 建模计划目录。");
            if (new long?[] { step.LevelId, step.ViewId, step.HostId, step.ElementId, step.TypeId, step.SystemTypeId, step.TopLevelId }.Any(id => id.HasValue && id.Value <= 0))
                throw new ArgumentException("ID 必须为正整数：" + step.Key);
            CheckRef(step.LevelId, step.LevelRef, keys, step.Key, "create_level");
            CheckRef(step.TopLevelId, step.TopLevelRef, keys, step.Key, "create_level");
            CheckRef(step.ViewId, step.ViewRef, keys, step.Key, "create_floor_plan");
            CheckRef(step.HostId, step.HostRef, keys, step.Key, "create_straight_wall");
            CheckRef(step.ElementId, step.ElementRef, keys, step.Key);
            foreach (var value in new[] { step.Name, step.Number, step.Text, step.Value, step.Parameter })
                if (value?.Length > 4000) throw new ArgumentException("文本过长：" + step.Key);
            if (new[] { step.HeightMm, step.OffsetMm, step.ElevationM, step.DiameterMm, step.WidthMm }.Any(value => value.HasValue && !SafeNumber(value.Value)))
                throw new ArgumentException("步骤数值超出范围：" + step.Key);
            if (step.Points != null && (step.Points.Length > 120 ||
                step.Points.Any(point => point == null || point.Length < 2 || point.Length > 3 || point.Any(value => !SafeNumber(value)))))
                throw new ArgumentException("点坐标无效：" + step.Key);
            if (step.Op != "create_beam" && step.Op != "create_pipe" && step.Op != "create_duct" && step.Op != "move_element" &&
                step.Points?.Any(point => point.Length != 2) == true)
                throw new ArgumentException("该步骤只接受二维点：" + step.Key);
            ValidateShape(step);
            if (new[] { "create_grid", "create_straight_wall", "create_beam", "create_pipe", "create_duct", "create_detail_line" }.Contains(step.Op) &&
                step.Points[0].SequenceEqual(step.Points[1])) throw new ArgumentException("线段两端不能重合：" + step.Key);
            keys.Add(step.Key, step.Op);
        }
        return plan;
    }

    private static void ValidateShape(NativeStep step)
    {
        bool Has(long? id, string key) => id.HasValue || !string.IsNullOrEmpty(key);
        bool Require(bool condition, string field) => condition ? true :
            throw new ArgumentException($"步骤「{step.Key}」（{step.Op}）缺少或无效字段 {field}。");
        bool Level() => Require(Has(step.LevelId, step.LevelRef), "levelId/levelRef");
        bool View() => Require(Has(step.ViewId, step.ViewRef), "viewId/viewRef");
        bool Type() => Require(step.TypeId.HasValue, "typeId");
        bool Name() => Require(!string.IsNullOrWhiteSpace(step.Name), "name");
        bool Target() => Require(Has(step.ElementId, step.ElementRef), "elementId/elementRef");
        bool Points(int min, int max) =>
            Require((step.Points?.Length ?? 0) >= min && step.Points.Length <= max, "points");
        bool needed;
        switch (step.Op)
        {
            case "create_level": needed = Name() && Require(step.ElevationM.HasValue && Math.Abs(step.ElevationM.Value) <= 10000, "elevationM"); break;
            case "create_grid": needed = Name() && Points(2, 2); break;
            case "create_straight_wall": needed = Level() && Type() && Points(2, 2) &&
                Require(step.HeightMm.HasValue && step.HeightMm > 0 && step.HeightMm <= 300000, "heightMm"); break;
            case "create_floor_by_profile": needed = Level() && Type() && Points(3, 120); break;
            case "create_room": needed = Level() && Points(1, 1) && Name() && Require(!string.IsNullOrWhiteSpace(step.Number), "number"); break;
            case "create_floor_plan": needed = Level() && Type() && Name(); break;
            case "create_3d_view": needed = Type() && Name(); break;
            case "create_detail_line": needed = View() && Points(2, 2); break;
            case "create_text_note": needed = View() && Type() && Points(1, 1) && Require(!string.IsNullOrWhiteSpace(step.Text), "text"); break;
            case "create_door":
            case "create_window": needed = Level() && Type() && Points(1, 1) &&
                Require(Has(step.HostId, step.HostRef), "hostId/hostRef"); break;
            case "create_family_instance": needed = Level() && Type() && Points(1, 1); break;
            case "create_beam": needed = Level() && Type() && Points(2, 2); break;
            case "create_structural_column": needed = Level() && Type() && Points(1, 1) && Require(Has(step.TopLevelId, step.TopLevelRef), "topLevelId/topLevelRef"); break;
            case "create_pipe": needed = Level() && Type() && Points(2, 2) && Require(step.SystemTypeId.HasValue && step.DiameterMm > 0 && !step.WidthMm.HasValue && !step.HeightMm.HasValue, "systemTypeId/diameterMm"); break;
            case "create_duct": needed = Level() && Type() && Points(2, 2) && Require(step.SystemTypeId.HasValue &&
                (step.DiameterMm > 0 && !step.WidthMm.HasValue && !step.HeightMm.HasValue || !step.DiameterMm.HasValue && step.WidthMm > 0 && step.HeightMm > 0), "systemTypeId/diameterMm 或 widthMm+heightMm"); break;
            case "create_sheet": needed = Name() && Require(!string.IsNullOrWhiteSpace(step.Number), "number"); break;
            case "move_element": needed = Target() && Points(1, 1) && Require(step.Points[0].Length == 3, "points[0] X/Y/Z"); break;
            case "set_parameter_values": needed = Target() && Require(!string.IsNullOrWhiteSpace(step.Parameter) && step.Value != null, "parameter/value"); break;
        }
    }

    private static void CheckRef(long? id, string reference, Dictionary<string, string> previous, string step, string op = null)
    {
        if (string.IsNullOrEmpty(reference)) return;
        if (id.HasValue || !previous.TryGetValue(reference, out var actual) || (op != null && op != actual))
            throw new ArgumentException($"步骤「{step}」引用「{reference}」无效，须引用前面的正确类型步骤且不能同时传 ID。");
    }

    private static bool SafeNumber(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value) <= 100000000;

    internal static string Fingerprint(NativePlan plan)
    {
        var fields = plan.Steps.Select(step => new object[]
        {
            step.Key, step.Op, step.Name, step.Number, step.Text, step.Value, step.Parameter,
            step.LevelId, step.LevelRef, step.TopLevelId, step.TopLevelRef, step.ViewId, step.ViewRef,
            step.HostId, step.HostRef, step.ElementId, step.ElementRef, step.TypeId, step.SystemTypeId,
            step.ElevationM, step.HeightMm, step.OffsetMm, step.DiameterMm, step.WidthMm, step.Points
        }).ToArray();
        var json = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(new object[] { plan.PlanId, fields });
        using var hash = SHA256.Create();
        return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(json)));
    }
}
