using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace BimBatch2024;

public sealed class AgentRequest
{
    public string Action { get; set; }
    public string Protocol { get; set; }
    public string RequestId { get; set; }
    public string DocumentToken { get; set; }
    public long[] ElementIds { get; set; }
    public string Query { get; set; }
    public string Origin { get; set; }
    public string Fingerprint { get; set; }
    public string Section { get; set; }
    public string AssetId { get; set; }
    public string JobId { get; set; }
    public BatchRequest Batch { get; set; }
    public NativePlan Plan { get; set; }
    public NativeQuery ModelQuery { get; set; }
    public ReferenceCommand Reference { get; set; }
}

internal sealed class QueuedJob
{
    internal string Id = Guid.NewGuid().ToString("N");
    internal BatchRequest Request;
    internal NativePlan Plan;
    internal ReferenceCommand Reference;
    internal string DocumentToken;
    internal string State = "queued";
    internal object Report;
}

internal sealed class BridgeCallException : InvalidOperationException
{
    internal string Code { get; }
    internal BridgeCallException(string code, string message) : base(message) { Code = code; }
}

internal sealed class AgentPipe : IDisposable
{
    private static readonly object gate = new object();
    private static readonly List<QueuedJob> jobs = new List<QueuedJob>();
    private static readonly Dictionary<string, (string Fingerprint, string Job)> dedupe = new Dictionary<string, (string, string)>(StringComparer.Ordinal);
    internal const string Protocol = "1.0";
    private readonly Func<FamilyIndex> library;
    private readonly Func<Task<object>> context;
    private readonly Func<string, long[], Task<object>> elements;
    private readonly Func<string, Task<bool>> validate;
    private readonly Func<bool> ready;
    private readonly Func<string, BatchRequest, FamilyIndex, Dictionary<string, FamilyHit>, Task<object>> preview;
    private readonly Func<NativeQuery, string, Task<object>> nativeQuery;
    private readonly Func<string, NativePlan, Task<object>> nativePreview;
    private readonly Func<string, object> referenceCatalog;
    private readonly Func<ReferenceCommand, string> referenceInspect;
    private readonly Func<ReferenceCommand, string, Task<object>> referenceRead;
    private readonly AgentDialogue dialogue=new AgentDialogue();
    private NamedPipeServerStream active;
    private bool stopped;
    private readonly object lifecycle = new object();
    private const int MaxBytes = 1_048_576;
    private readonly string name = "BimBatch2024." + Process.GetCurrentProcess().Id;
    internal AgentPipe(FamilyIndex index) : this(() => index) { }
    internal AgentPipe(Func<FamilyIndex> library, Func<Task<object>> context = null,
        Func<string, long[], Task<object>> elements = null, Func<string, Task<bool>> validate = null, Func<bool> ready = null,
        Func<string, BatchRequest, FamilyIndex, Dictionary<string, FamilyHit>, Task<object>> preview = null,
        Func<NativeQuery, string, Task<object>> nativeQuery = null, Func<string, NativePlan, Task<object>> nativePreview = null,
        Func<string, object> referenceCatalog = null, Func<ReferenceCommand, string> referenceInspect = null,
        Func<ReferenceCommand, string, Task<object>> referenceRead = null)
    {
        this.library = library;
        this.context = context ?? (() => throw NotReady());
        this.elements = elements ?? ((_, __) => throw NotReady());
        this.validate = validate ?? (_ => throw NotReady());
        this.ready = ready ?? (() => false);
        this.preview = preview ?? ((_, __, ___, ____) => throw NotReady());
        this.nativeQuery = nativeQuery ?? ((_, __) => throw NotReady());
        this.nativePreview = nativePreview ?? ((_, __) => throw NotReady());
        this.referenceCatalog = referenceCatalog ?? (_ => throw NotReady());
        this.referenceInspect = referenceInspect ?? (_ => throw NotReady());
        this.referenceRead = referenceRead ?? ((_, __) => throw NotReady());
    }

    private static BridgeCallException NotReady() => new BridgeCallException("host_not_ready", "Revit 后台执行器尚未就绪。");

    internal void Start() => new Thread(Listen) { IsBackground = true, Name = "BimBatch2024 Agent" }.Start();

    private void Listen()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        while (true)
        {
            try
            {
                NamedPipeServerStream server;
                lock (lifecycle)
                {
                    if (stopped) return;
                    active = server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security);
                }
                using (server)
                {
                    server.WaitForConnection();
                    using var timeout = new Timer(_ => server.Dispose(), null, 12_000, Timeout.Infinite);
                    var json = new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 24 };
                    AgentRequest request = null;
                    object response;
                    try
                    {
                        var line = ReadLine(server);
                        request = json.Deserialize<AgentRequest>(line);
                        ValidateWireRows(json, line, request);
                        response = Handle(request);
                    }
                    catch (BridgeCallException ex) { response = new { ok = false, code = ex.Code, error = ex.Message }; }
                    catch (ArgumentException ex) { response = new { ok = false, code = "invalid_arguments", error = ex.Message }; }
                    catch (Exception ex) { response = new { ok = false, code = "request_failed", error = ex.Message }; }
                    string data;
                    try { data = json.Serialize(response); }
                    catch (InvalidOperationException) { data = json.Serialize(new { ok = false, code = "result_too_large", error = "结果超出桥接容量。请缩小查询范围。" }); }
                    try{if (!string.IsNullOrEmpty(request?.Protocol))
                    {
                        var envelope = json.Deserialize<Dictionary<string, object>>(data);
                        envelope["protocol"] = Protocol;
                        envelope["requestId"] = request.RequestId;
                        data = json.Serialize(envelope);
                    }
                    }catch(InvalidOperationException){data=json.Serialize(new{ok=false,code="result_too_large",error="请缩小查询范围"});}
                    var output = Encoding.UTF8.GetBytes(data + "\n");
                    if (output.Length > MaxBytes) output = Encoding.UTF8.GetBytes(json.Serialize(new { ok = false, code = "result_too_large", error = "结果超出桥接容量。" }) + "\n");
                    server.Write(output, 0, output.Length);
                    server.Flush();
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (UnauthorizedAccessException) { return; }
        }
    }

    internal object Handle(AgentRequest request)
    {
        if (request == null) throw new BridgeCallException("invalid_request", "请求必须为 JSON 对象。");
        var versioned = !string.IsNullOrEmpty(request.Protocol);
        if (versioned && request.Protocol != Protocol)
            throw new BridgeCallException("unsupported_protocol", "请先用 hello 协商本地接口版本。");
        switch (request.Action)
        {
            case "hello":
                return new
                {
                    ok = true, protocol = Protocol, processId = Process.GetCurrentProcess().Id, modelReady = ready(),
                    actions = new[] { "hello", "context", "elements", "search", "types", "preview", "stage", "status", "cancel", "native_catalog", "query_model", "preview_plan", "stage_plan", "reference_catalog", "reference_read", "reference_stage", "agent_preview", "agent_share", "agent_ask", "agent_poll", "agent_stop" },
                    geometry=GeometryRecord.Capabilities(), writeApproval = "revit_ui", maxBatchRows = Input.MaxRows, maxElementIds = 100
                };
            case "context":
                return new { ok = true, context = Wait(context()) };
            case "elements":
                RequiredToken(request);
                if (request.ElementIds == null || request.ElementIds.Length == 0 || request.ElementIds.Length > 100
                    || request.ElementIds.Any(id => id <= 0))
                    throw new BridgeCallException("invalid_arguments", "elementIds 需要 1–100 个正整数。");
                return new { ok = true, result = Wait(elements(request.DocumentToken, request.ElementIds.Distinct().ToArray())) };
            case "search":
                return new { ok = true, hits = library().Search(request.Query, request.Section, 12) };
            case "types":
                return new { ok = true, catalog = library().Types(request.AssetId) };
            case "preview":
                RequiredToken(request);
                var batch = Input.Validate(request.Batch);
                var index = library();
                var hits = index.Find(batch.Rows.Select(row => row.AssetId));
                return new { ok = true, result = Wait(preview(request.DocumentToken, batch, index, hits)) };
            case "native_catalog":
                return new { ok = true, operations = NativeContract.OperationNames, queries = NativeContract.Queries, maxSteps = NativeContract.MaxSteps };
            case "query_model":
                RequiredToken(request);
                return new { ok = true, result = Wait(nativeQuery(request.ModelQuery, request.DocumentToken)) };
            case "preview_plan":
                RequiredToken(request);
                return new { ok = true, result = Wait(nativePreview(request.DocumentToken, NativeContract.Validate(request.Plan))) };
            case "agent_preview":
            case "agent_share":
                if(!versioned)throw new ArgumentException("要求协议 1.0");
                RequiredToken(request);
                return dialogue.Scoped(request,c=>Wait(referenceRead(c,request.DocumentToken)));
            case "agent_ask":
            case "agent_poll":
            case "agent_stop":
                if(!versioned) throw new ArgumentException("诊断要求协议 1.0");
                RequiredToken(request);
                return request.Action=="agent_ask"?dialogue.Start(request,context,referenceRead):dialogue.Status(request);
            case "reference_catalog":
                return new { ok = true, result = referenceCatalog(request.Query) };
            case "reference_read":
                if(request.Reference==null)throw new BridgeCallException("invalid_arguments","缺少 reference");
                RequiredToken(request);
                return new { ok = true, result = Wait(referenceRead(request.Reference, request.DocumentToken)) };
            case "reference_stage":
                if(request.Reference==null)throw new BridgeCallException("invalid_arguments","缺少 reference");
                if (!versioned) throw new BridgeCallException("unsupported_protocol", "reference_stage 需要协议 1.0。");
                referenceInspect(request.Reference);
                return Stage(request, true, reference: request.Reference);
            case "stage_plan":
                if (!versioned) throw new BridgeCallException("unsupported_protocol", "stage_plan 需要协议 1.0。");
                return Stage(request, true, NativeContract.Validate(request.Plan));
            case "stage":
                return Stage(request, versioned);
            case "status":
            case "cancel":
                lock (gate)
                {
                    var job = jobs.Find(item => item.Id == request.JobId);
                    if (job == null) throw new BridgeCallException("job_not_found", "未找到任务；历史记录可能已经过期或 Revit 已重启。");
                    if (request.Action == "cancel")
                    {
                        if (job.State != "queued" && job.State != "cancelled")
                            throw new BridgeCallException("already_received", "任务已被侧栏接收，请在 Revit 中处理。");
                        job.State = "cancelled";
                    }
                    return Snapshot(job);
                }
            default:
                throw new BridgeCallException("unknown_action", "不支持此动作。请调用 hello 获取目录。");
        }
    }

    private object Stage(AgentRequest request, bool versioned, NativePlan plan = null, ReferenceCommand reference = null)
    {
        var input = plan == null && reference == null ? Input.Validate(request.Batch) : null;
        var requestId = request.RequestId;
        var token = request.DocumentToken;
        string fingerprint = null;
        if (versioned)
        {
            RequiredToken(request);
            if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 120)
                throw new BridgeCallException("invalid_arguments", "stage 需要长度为 1–120 的 requestId。");
            var canonical = reference != null ? "reference:" + ReferenceTools.Canonical(reference) :
                plan != null ? "plan:" + NativeContract.Fingerprint(plan) :
                "batch:" + new JavaScriptSerializer { MaxJsonLength = MaxBytes }.Serialize(input);
            using var sha = System.Security.Cryptography.SHA256.Create();
            fingerprint = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(token + "\n" + canonical)));
            lock (gate)
                if (dedupe.TryGetValue(requestId, out var previous))
                {
                    if (previous.Fingerprint != fingerprint)
                        throw new BridgeCallException("request_conflict", "相同 requestId 已用于不同任务。");
                    var prior = jobs.Find(job => job.Id == previous.Job);
                    if (prior == null) throw new BridgeCallException("job_expired", "相同任务已经提交，但结果已过期；需先读回项目。");
                    return Snapshot(prior);
                }
            Wait(validate(token));
        }
        lock (gate)
        {
            if (jobs.Any(job => job.State == "queued"))
                throw new BridgeCallException("queue_busy", "已有待接收任务，请先在 Revit 侧栏接收或取消。");
            if (versioned && dedupe.Count >= 4096)
                throw new BridgeCallException("journal_full", "任务日志达到单进程上限。");
            var job = new QueuedJob { Request = input, Plan = plan, Reference = reference, DocumentToken = versioned ? token : null };
            jobs.Add(job);
            if (versioned) dedupe.Add(requestId, (fingerprint, job.Id));
            var removable = jobs.FindIndex(item => item.State == "cancelled" || item.State == "committed" ||
                item.State == "not_committed" || item.State == "completed" || item.State == "failed" || item.State == "replaced");
            if (jobs.Count > 64)
            {
                if (removable == -1)
                {
                    jobs.Remove(job);
                    if (versioned) dedupe.Remove(requestId);
                    throw new BridgeCallException("journal_full", "请先处理侧栏中未完成的任务。");
                }
                jobs.RemoveAt(removable);
            }
            return Snapshot(job);
        }
    }

    private static object Snapshot(QueuedJob job) => new
    { ok = true, jobId = job.Id, state = job.State, documentToken = job.DocumentToken, report = job.Report };

    private static void RequiredToken(AgentRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DocumentToken) || request.DocumentToken.Length > 120)
            throw new BridgeCallException("document_required", "请先调用 context，传入返回的 documentToken。");
    }

    private static T Wait<T>(Task<T> task)
    {
        if (!Task.WhenAny(task, Task.Delay(7000)).GetAwaiter().GetResult().Equals(task))
            throw new BridgeCallException("host_busy", "等候 Revit 主线程超时。本次请求未提交建模操作。");
        return task.GetAwaiter().GetResult();
    }

    internal static QueuedJob Take()
    {
        lock (gate)
        {
            var job = jobs.Find(item => item.State == "queued");
            if (job != null) job.State = "received";
            return job;
        }
    }

    internal static void Report(QueuedJob job, string state, List<RowResult> rows, List<string> warnings = null)
    {
        if (job == null) return;
        lock (gate)
        {
            job.State = state;
            job.Report = new { total = rows?.Count ?? 0,
                counts = rows?.GroupBy(row => row.Status).ToDictionary(group => group.Key, group => group.Count()),
                rows = rows?.Where(row => row.Status != "ready" && row.Status != "pending_load").Take(200).ToList(),
                warnings = warnings?.Distinct().Take(25).ToList() };
        }
    }

    internal static void ReportReference(QueuedJob job, string state, object output)
    {
        if (job == null) return;
        lock (gate) { job.State = state; job.Report = output; }
    }

    private static void ValidateWireRows(JavaScriptSerializer json, string line, AgentRequest request)
    {
        if (request?.Protocol != Protocol || (request.Action != "preview" && request.Action != "stage")) return;
        var root = json.DeserializeObject(line) as Dictionary<string, object>;
        var batch = Property(root, "batch") as Dictionary<string, object>;
        var rows = Property(batch, "rows") as System.Collections.IEnumerable;
        if (rows == null || rows.Cast<object>().Any(row => !(row is Dictionary<string, object> fields) ||
            !Number(Property(fields, "x")) || !Number(Property(fields, "y"))))
            throw new BridgeCallException("invalid_arguments", "每一行必须显式提供 X 和 Y 数值（毫米）。");
    }

    private static object Property(Dictionary<string, object> fields, string name) =>
        fields?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool Number(object value) => value is int || value is long || value is decimal || value is double;

    private static string ReadLine(Stream stream)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        while (bytes.Length <= MaxBytes)
        {
            var count = stream.Read(buffer, 0, buffer.Length);
            if (count == 0) break;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, count);
            bytes.Write(buffer, 0, end < 0 ? count : end);
            if (bytes.Length > MaxBytes) break;
            if (end >= 0) return new UTF8Encoding(false, true).GetString(bytes.ToArray());
        }
        throw new IOException("需要一行 UTF-8 JSON，最大 1 MiB。");
    }

    public void Dispose()
    {
        lock (lifecycle)
        {
            dialogue.Stop();
            stopped = true;
            active?.Dispose();
        }
    }
}
