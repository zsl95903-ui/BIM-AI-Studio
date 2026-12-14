using System.Text.Json;
using Autodesk.Revit.UI;

namespace ReVitAI.Bridge;

/// <summary>Runs in the Revit 2024 process. The caller is responsible for ExternalEvent and approval.</summary>
public sealed class ReferenceRuntime
{
    private readonly ToolDispatcher dispatcher = new();

    public string Catalog(string? match)
    {
        var tools = dispatcher.Tools.Where(tool => string.IsNullOrWhiteSpace(match) ||
           tool.Name.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0 ||
           tool.Category.IndexOf(match, StringComparison.OrdinalIgnoreCase) >= 0)
          .OrderBy(tool => tool.Name).Select(tool => new
          {
              tool.Name, tool.Description, tool.Category, tool.Mutating, tool.RequiresTransaction,
              tool.RequiresActiveDocument,
              approvalRequired = !ReadOnly(tool),
              supportedDryRun = dispatcher.SupportsDryRun(tool.Name),
              schema = tool.InputSchema
          }).ToArray();
        return JsonSerializer.Serialize(new { count = tools.Length, total = dispatcher.Tools.Count, tools }, Json.Options);
    }

    public string Inspect(string name, string args)
    {
        var tool = Tool(name);
        using var json = JsonDocument.Parse(args);
        dispatcher.ValidateArguments(tool.Name, json.RootElement);
        return JsonSerializer.Serialize(new { tool.Name, tool.Description, tool.Category, approvalRequired = !ReadOnly(tool, json.RootElement) }, Json.Options);
    }

    public string InvokeSidebar(UIApplication app,string args){
        var isolated=new ReferenceRuntime();
        isolated.dispatcher.SidebarStrict=true;
        return isolated.Invoke(app,"apply_drawing_plan",args,true);
    }

    public string Invoke(UIApplication app, string name, string args, bool approved)
    {
        var tool = Tool(name);
        using var json = JsonDocument.Parse(args);
        if (!approved && !ReadOnly(tool, json.RootElement))
            throw new InvalidOperationException("该工具需要通过 Revit 侧栏审批。");
        var result = dispatcher.ExecuteOnRevitThread(app, new PendingCommand
        {
            Tool = tool.Name, Arguments = json.RootElement,
            Completion = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously)
        });
        try
        {
            var jsonResult = JsonSerializer.Serialize(result, Json.Options);
            if (jsonResult.Length <= 500000) return jsonResult;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { }
        return JsonSerializer.Serialize(new { resultUnavailable = true,
            message = "工具已返回，但结果无法完整回传。请读回模型或文件后再决定是否重试。" }, Json.Options);
    }

    private ToolDefinition Tool(string name) => dispatcher.Tools.FirstOrDefault(tool => tool.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
       ?? throw new ArgumentException("未在 2024 参考工具目录找到：" + name);

    private static bool ReadOnly(ToolDefinition tool, JsonElement args = default) =>
       ToolDispatcher.IsVisibilityStatus(tool.Name, args) || !tool.Mutating &&
       (tool.Name.StartsWith("get_", StringComparison.Ordinal) || tool.Name.StartsWith("query_", StringComparison.Ordinal)
        || tool.Name is "ping" or "element_query" or "filter_elements" or "check_collision" or "mep_system_query"
            or "insulation_query" or "material_query" or "read_schedule_data" or "cad_layer_manager");
}
