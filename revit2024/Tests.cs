using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;

namespace BimBatch2024;

internal static class Checks
{
    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAILED: " + message);
        Console.WriteLine("PASS: " + message);
    }

    internal static void Reject(Action action, string message)
    {
        try { action(); }
        catch (ArgumentException) { Console.WriteLine("PASS: " + message); return; }
        throw new InvalidOperationException("FAILED: " + message);
    }

    [STAThread]
    internal static void Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length==2 && args[0]=="dialogue-fixture")
        {
            var json=new JavaScriptSerializer();
            var fixture=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(args[1]));
            try
            {
                using var bridge=new AgentPipe(()=>null,context:()=>Task.FromResult<object>(new{document=new{documentToken="snapshot"},selection=new[]{new{id=fixture["windowId"]}}}),referenceRead:(c,t)=>{
                    var field=c.Tool==WallOpenings.Related?"wallId":"windowId";
                    if(WindowCut.Id(c,field)!=Convert.ToInt64(fixture[field]) || !fixture.ContainsKey(c.Tool)) throw new ArgumentException("该快照没有此数据");
                    return Task.FromResult(fixture[c.Tool]);
                });
                bridge.Start();
                string testPid=Process.GetCurrentProcess().Id.ToString();
                string previous=null;
                foreach(string question in new[]{(string)fixture["question"],(string)fixture["followup"]})
                {
                    var dialogueJob=Guid.NewGuid().ToString("N");
                    var start=Request(testPid,json.Serialize(new{protocol="1.0",action="agent_ask",requestId=dialogueJob,jobId=previous,documentToken="snapshot",query=question}));
                    if(!start.Contains("running")) throw new Exception(start);
                    string status;
                    do
                    {
                        Thread.Sleep(400);
                        status=Request(testPid,json.Serialize(new{protocol="1.0",action="agent_poll",documentToken="snapshot",jobId=dialogueJob}));
                    }while(status.Contains("\"state\":\"running\""));
                    Console.WriteLine(status);
                    if(!status.Contains("completed"))throw new Exception("未完成");
                    previous=dialogueJob;
                }
            }catch(Exception ex){Console.WriteLine(ex.Message);Environment.ExitCode=1;}
            return;
        }
        if (args.Length==1 && args[0]=="agent-smoke") { try {AgentSmoke().GetAwaiter().GetResult();} catch(Exception e){Console.WriteLine(e.GetType().Name+" "+e.Message);Environment.ExitCode=1;} return; }
        if (args.Length == 3 && args[0] == "render-ui")
        {
            AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
            {
                var name = new System.Reflection.AssemblyName(e.Name).Name;
                return name.StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase)
                    ? System.Reflection.Assembly.LoadFrom(Path.Combine(args[1], name + ".dll")) : null;
            };
            RenderUi(args[2]);
            return;
        }
        if (args.Length == 4 && args[0] == "attachments")
        {
            var files = args.Skip(1).Select(path => new DrawingAttachment(path)).ToArray();
            var summaries = DrawingAttachment.ReadSummaries(files, CancellationToken.None).GetAwaiter().GetResult();
            Check(summaries[0].Contains("PDF 文本摘要") && summaries[0].Contains("第 1 页"), "extract actual PDF text");
            Check(summaries[1].Contains("DWG 模型空间摘要") && summaries[1].Contains("实体数"), "extract actual DWG layers and entities");
            Check(summaries[2].Contains("没有可提取文字"), "PDF without a text layer has an explicit fallback");
            Console.WriteLine($"Summary lengths: {summaries[0].Length}, {summaries[1].Length}, {summaries[2].Length}");
            return;
        }
        if (args.Length == 3 && args[0] == "pipe")
        {
            Console.WriteLine(Request(args[1], args[2]));
            return;
        }
        if (args.Length == 3 && args[0] == "index")
        {
            var local = new FamilyIndex(args[1], args[2]);
            var timer = Stopwatch.StartNew();
            var count = local.Ensure(true);
            Console.WriteLine($"actualIndexCount={count} buildMs={timer.ElapsedMilliseconds}");
            foreach (var query in new[] { "门", "防火门", "结构", "窗", "柱" })
            {
                timer.Restart();
                var hits = local.Search(query);
                Console.WriteLine($"query={query} count={hits.Count} ms={timer.Elapsed.TotalMilliseconds:F2}");
            }
            return;
        }
        var directory = Path.Combine(Path.GetTempPath(), "BimBatch2024.Tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "Chinese", "建筑", "门"));
        Directory.CreateDirectory(Path.Combine(directory, "Chinese", "家具"));
        var root = Path.Combine(directory, "Chinese");
        var library = new FamilyIndex(root, Path.Combine(directory, "catalog.sqlite"));
        File.WriteAllText(Path.Combine(root, "建筑", "门", "防火门.rfa"), "");
        File.WriteAllText(Path.Combine(root, "建筑", "门", "防火门.txt"), ",宽度##LENGTH##MILLIMETERS\r\n900x2100,900");
        File.WriteAllText(Path.Combine(root, "家具", "桌子.rfa"), "");
        for (var i = 0; i < 4500; i++)
            File.WriteAllText(Path.Combine(root, "家具", $"测试桌 {i}.rfa"), "");
        var timerBuild = Stopwatch.StartNew();
        Check(library.Ensure() == 4502, "SQLite indexed 4502 .rfa entries");
        Console.WriteLine($"syntheticBuildMs={timerBuild.ElapsedMilliseconds}");
        var hit = library.Search("搜索族 防火门").Single();
        Check(hit.HasTypeCatalog && hit.Section == "建筑", "Chinese term and catalog flag");
        Check(library.Search("门", "家具").Count == 0 && library.Search("门", "建筑").Count == 1,
            "single Chinese character and section filter");
        Check(library.Search("测试桌", limit: 7).Count == 7, "bounded search");
        Check(new JavaScriptSerializer().Serialize(library.Types(hit.AssetId)).Contains("900x2100"), "catalog metadata");
        Directory.Move(root, root + "-offline");
        Check(library.Search("防火门").Single().AssetId == hit.AssetId, "query works with source tree offline");
        var csv = string.Join(",", Input.Headers) + "\r\nA,首层,门,\"甲,乙\",,12,34,,";
        var job = Input.ReadCsv("test", csv);
        Check(job.Rows.Single().Type == "甲,乙" && job.Rows.Single().X == 12, "CSV quoting and units");
        Reject(() => Input.ReadCsv("test", csv + "\r\nA,首层,门,,,,0,,"), "malformed or duplicate row rejected");
        Reject(() => { job.Rows[0].X = double.NaN; Input.Validate(job); }, "non-finite coordinate rejected");
        using var pipe = new AgentPipe(library);
        pipe.Start();
        var pid = Process.GetCurrentProcess().Id.ToString();
        var result = Request(pid, "{\"Action\":\"search\",\"Query\":\"防火门\"}");
        Check(result.Contains(hit.AssetId), "named pipe reaches real index");
        var staged = Request(pid, "{\"Action\":\"stage\",\"Batch\":{\"BatchId\":\"task\",\"Rows\":[{\"Key\":\"r1\",\"Level\":\"首层\",\"Family\":\"门\",\"X\":1,\"Y\":2}]}}");
        Check(staged.Contains("queued"), "structured Agent batch accepted");
        var accepted = AgentPipe.Take();
        Check(accepted.Request.BatchId == "task" && accepted.Request.Rows.Single().X == 1, "staged task binds to UI entry");
        AgentPipe.Report(accepted, "committed", new List<RowResult> { new RowResult { Status = "created", ElementId = 200 } });
        Check(Request(pid, "{\"Action\":\"status\",\"JobId\":\"" + accepted.Id + "\"}").Contains("committed"), "Agent result round trip");
        Check(Request(pid, "{\"Action\":\"execute_code\"}").Contains("\"ok\":false"), "unsupported actions rejected");
        pipe.Dispose();
        TestVersionedBridge(library, pid);
        TestNativeContracts();
        TestDoorIntents();
        TestModel().GetAwaiter().GetResult();
    }

    private static void TestNativeContracts()
    {
        var plan = new NativePlan { PlanId = "native-test", Steps = new List<NativeStep>
        {
            new NativeStep { Key = "L1", Op = "create_level", Name = "首层", ElevationM = 0 },
            new NativeStep { Key = "W1", Op = "create_straight_wall", LevelRef = "L1", TypeId = 10, HeightMm = 3000,
                Points = new[] { new[] { 0d, 0d }, new[] { 5000d, 0d } } },
            new NativeStep { Key = "D1", Op = "create_door", LevelRef = "L1", HostRef = "W1", TypeId = 11,
                Points = new[] { new[] { 1400d, 0d } } }
        }};
        Check(NativeContract.OperationNames.Length == 19 && NativeContract.Queries.Length == 13, "expanded native catalog");
        Check(NativeContract.Validate(plan).Steps.Count == 3, "validate level-wall-hosted-door workflow");
        var original = NativeContract.Fingerprint(plan);
        plan.Steps[1].HeightMm = 3200;
        Check(NativeContract.Fingerprint(plan) != original, "changed workflow has a different persistent fingerprint");
        plan.Steps[2].HostRef = "L1";
        Reject(() => NativeContract.Validate(plan), "door rejects a non-wall step reference");
        plan.Steps[2].HostRef = "W1";
        plan.Steps[1].LevelRef = "D1";
        Reject(() => NativeContract.Validate(plan), "forward/circular references are rejected");
        plan.Steps[1].LevelRef = "L1";
        plan.Steps[1].Points[1] = new[] { 0d, 0d };
        Reject(() => NativeContract.Validate(plan), "zero-length wall does not reach Revit");
        plan.Steps[1].Points[1] = new[] { 5000d, 0d };
        plan.Steps.RemoveAt(2);
        plan.Steps.Add(new NativeStep { Key = "MEP", Op = "create_duct", LevelRef = "L1", TypeId = 12, SystemTypeId = 13,
            Points = new[] { new[] { 0d, 100d, 2500d }, new[] { 6000d, 100d, 2500d } }, WidthMm = 500, HeightMm = 350 });
        Check(NativeContract.Validate(plan).Steps.Count == 3, "rectangular duct accepts explicit dimensions");
        plan.Steps.Last().DiameterMm = 300;
        Reject(() => NativeContract.Validate(plan), "duct rejects conflicting round and rectangular dimensions");
    }

    private static void TestVersionedBridge(FamilyIndex library, string pid)
    {
        const string token = "doc-test";
        using var endpoint = new AgentPipe(() => library,
            () => Task.FromResult<object>(new { document = new { documentToken = token } }),
            (document, ids) => Task.FromResult<object>(new { documentToken = document, count = ids.Length }),
            document => document == token ? Task.FromResult(true) :
                throw new BridgeCallException("document_changed", "changed"),
            () => true,
            (document, batch, index, hits) => Task.FromResult<object>(new { canSubmit = true, count = batch.Rows.Count }),
            (query, document) => Task.FromResult<object>(new { tool = query.Tool }),
            (document, plan) => Task.FromResult<object>(new { canSubmit = true, count = plan.Steps.Count }));
        endpoint.Start();
        var json = new JavaScriptSerializer();
        Dictionary<string, object> Call(string body) => json.Deserialize<Dictionary<string, object>>(Request(pid, body));
        Check((string)Call("{\"protocol\":\"1.0\",\"action\":\"hello\"}")["protocol"] == "1.0", "versioned capabilities");
        Check((string)Call("{\"protocol\":\"2.0\",\"action\":\"hello\"}")["code"] == "unsupported_protocol", "reject unsupported version");
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"context\"}")["ok"], "context reaches backend");
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"elements\",\"documentToken\":\"doc-test\",\"elementIds\":[51]}")["ok"], "element read-through");
        const string batch = "{\"batchId\":\"v1\",\"rows\":[{\"key\":\"a\",\"level\":\"标高 1\",\"family\":\"门\",\"x\":0,\"y\":0}]}";
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"preview\",\"documentToken\":\"doc-test\",\"batch\":" + batch + "}")["ok"], "preview validates without queueing");
        const string stage = "{\"protocol\":\"1.0\",\"action\":\"stage\",\"requestId\":\"r-1\",\"documentToken\":\"doc-test\",\"batch\":" + batch + "}";
        Check((string)Call(stage.Replace(token, "wrong"))["code"] == "document_changed", "stage checks document binding");
        Check((string)Call(stage.Replace(",\"x\":0", ""))["code"] == "invalid_arguments", "missing X cannot silently become zero");
        var first = Call(stage);
        var id = (string)first["jobId"];
        Check((string)Call(stage)["jobId"] == id, "stage retries use the same job");
        Check((string)Call(stage.Replace("\"x\":0", "\"x\":1"))["code"] == "request_conflict", "different payload cannot reuse requestId");
        Check((string)Call("{\"protocol\":\"1.0\",\"action\":\"cancel\",\"jobId\":\"" + id + "\"}")["state"] == "cancelled",
            "queued operation can be cancelled");
        Check((string)Call(stage)["state"] == "cancelled", "cancelled retry cannot revive a job");
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"native_catalog\"}")["ok"], "native tool catalogue discovery");
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"query_model\",\"documentToken\":\"doc-test\",\"modelQuery\":{\"tool\":\"get_all_grids\"}}")["ok"], "native query forwarded");
        const string plan = "{\"planId\":\"native-1\",\"steps\":[{\"key\":\"L1\",\"op\":\"create_level\",\"name\":\"测试标高\",\"elevationM\":10}]}";
        Check((bool)Call("{\"protocol\":\"1.0\",\"action\":\"preview_plan\",\"documentToken\":\"doc-test\",\"plan\":" + plan + "}")["ok"], "native model plan is preflighted");
        const string stagePlan = "{\"protocol\":\"1.0\",\"action\":\"stage_plan\",\"requestId\":\"r-native\",\"documentToken\":\"doc-test\",\"plan\":" + plan + "}";
        var native = Call(stagePlan);
        if (!native.TryGetValue("state", out var state) || (string)state != "queued")
        { Console.WriteLine(json.Serialize(native)); Environment.Exit(1); }
        var replay = Call(stagePlan);
        if (!replay.TryGetValue("jobId", out var jobId))
        { Console.WriteLine(json.Serialize(replay)); Environment.Exit(1); }
        Check((string)jobId == (string)native["jobId"], "native plan staged and deduplicated");
        var received = AgentPipe.Take();
        Check(received.Plan.PlanId == "native-1" && received.DocumentToken == token && received.Request == null, "native plan arrives scoped at the side pane");

    }

    private static void TestDoorIntents()
    {
        var levels = new[] { (Name: "标高 15", Meters: 15.12), (Name: "屋面", Meters: 15.65),
            (Name: "小屋面", Meters: 16.00), (Name: "标高 1", Meters: 0.0), (Name: "标高 10", Meters: 31.2) };
        Check(DoorIntent.TryParse("你给我选中这道门移到，15点几米屋面这个标高上。", out var command),
            "the reported selected-door request routes to Revit");
        var target = DoorIntent.Match(command, levels, level => level.Name, level => level.Meters);
        Check(target.Count == 1 && target[0].Name == "屋面", "roof wording and 15.x range resolve together");
        var otherRoof = levels.Concat(new[] { (Name: "东屋面", Meters: 15.86) });
        var broad = DoorIntent.ParseTarget("移到 15点几米的屋顶");
        Check(DoorIntent.Match(broad, otherRoof, level => level.Name, level => level.Meters).Count == 2,
            "ambiguous candidates are retained for clarification");
        var explicitLevel = DoorIntent.ParseTarget("请把选中的门移到标高 10");
        Check(DoorIntent.Match(explicitLevel, levels, level => level.Name, level => level.Meters).Single().Name == "标高 10",
            "exact level name does not match another level number prefix");
        Check(!DoorIntent.TryParse("怎么把选中的门移动到屋面标高", out _) &&
            !DoorIntent.TryParse("不要把这扇门移到屋面", out _), "questions and negative commands stay outside the move route");
    }

    private static async Task AgentSmoke()
    {
        var settings=ModelSettings.Load();
        var json=new JavaScriptSerializer();
        var testWindow=new AgentSession(json.Serialize(WindowCut.Contracts.ToArray()));
        bool checkedWindow=false;
        var testClient=new ModelClient();
        var draft=await testWindow.Run(()=>testClient.Send(settings,"选中的窗没切透旁边的墙，帮我检查并补开洞",false,CancellationToken.None,referenceContext:"虚拟测试，selectionIds=[112]",session:testWindow),
            c=>{if(!WindowCut.Local(c.Tool)) throw new ArgumentException("只能检查窗和补切邻墙");WindowCut.Inspect(c);
            if(WindowCut.Id(c,"windowId")!=112) throw new ArgumentException("请使用选择集");
            if(c.Tool==WindowCut.Preview)return false;
            if(!checkedWindow || WindowCut.Id(c,"wallId")!=214) throw new ArgumentException("先检查可处理墙");return true;},
            c=>{checkedWindow=true;return Task.FromResult(json.Serialize(new {windowId=112,hostId=213,hostBlockedPercent=0,walls=new[]{new{wallId=214,eligible=true,blockedPercent=100}}}));},Console.WriteLine,CancellationToken.None);
        Check(draft.Reference?.Tool==WindowCut.Cut && testWindow.Waiting,"live window inspection reaches adjacent wall approval");
        var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"beam-contracts.json");
        var tools=File.Exists(file)?File.ReadAllText(file):json.Serialize(BeamLayout.Contracts.ToArray());
        var session=new AgentSession(tools);
        var client=new ModelClient();
        var ct=CancellationToken.None;
        var fingerprint="F7845895384ACCC269B744F83F92C6CD82AC26A330D45DB829ADFAE01751F65E";
        var seen=false;
        var result=await session.Run(()=>client.Send(settings,"在屋面层布置梁，原位照搬4层的所有梁、尺寸规格及布置",false,ct,
            referenceContext:"虚拟测试楼层 2F id 102，4F id 104，屋面 id 108，屋顶 id 109。先 preview_beam_layout，再使用回执签名调用 replicate_beam_layout。",session:session),
            c=>{if(!BeamLayout.IsLocal(c.Tool))throw new ArgumentException("仅测试跨层梁工具"); BeamLayout.Inspect(c);
                if(Convert.ToInt64(c.Arguments["sourceLevelId"])!=104||Convert.ToInt64(c.Arguments["targetLevelId"])!=108)throw new ArgumentException("楼层错误");
                if(c.Tool=="preview_beam_layout")return false;
                if(!seen || fingerprint!=(string)c.Arguments["fingerprint"])throw new ArgumentException("签名不符");
                return true;},
            c=>{seen=true;return Task.FromResult(json.Serialize(new {source="4F",target="屋面",count=12,fingerprint}));},Console.WriteLine,ct);
        Console.WriteLine(result.Action+" "+result.Text);
        Check(result.Reference?.Tool=="replicate_beam_layout" && session.Waiting,"live model reached approval with matching levels and fingerprint");
    }

    private static async Task TestModel()
    {
        var settings = ModelSettings.Create("https://example.invalid/v1", "test-model", "sample-secret", null, false);
        Check(settings.Key() == "sample-secret" && settings.ProtectedKey != "sample-secret", "Windows DPAPI protects the key");
        Check(settings.Endpoint.EndsWith("/v1/chat/completions", StringComparison.Ordinal), "OpenAI endpoint normalization");
        Reject(() => ModelSettings.ParseEndpoint("http://example.invalid/v1"), "non-local HTTP rejected");
        Reject(() => ModelSettings.Create("https://other.invalid/v1", "test-model", "", settings, false),
            "key is not reused for a different API host");
        using var handler = new FakeCompletion();
        using var http = new HttpClient(handler);
        var service = new ModelClient(http);
        handler.Content = "{\"Action\":\"search\",\"Query\":\"防火门\"}";
        var result = await service.Send(settings, "帮我搜索防火门", false, CancellationToken.None);
        Check(result.Action == "search" && result.Query == "防火门" && handler.Calls == 1, "one API turn returns local search intent");
        Check(handler.Authority == "sample-secret" && handler.Body.Contains("帮我搜索防火门") &&
            !handler.Body.Contains("sample-secret"), "prompt and credential use separate HTTP fields");
        handler.Content = "{\"Action\":\"stage\",\"Batch\":{\"BatchId\":\"mock\",\"Rows\":[{\"Key\":\"A\",\"Level\":\"1\",\"Family\":\"桌子\",\"X\":1,\"Y\":2}]}}";
        result = await service.Send(settings, "prepare", false, CancellationToken.None);
        Check(result.Batch.Rows.Single().Y == 2 && result.Action == "stage", "model output becomes a validated draft");
        handler.Content = handler.Content.Replace(",\"Y\":2", "");
        try
        {
            await service.Send(settings, "prepare", false, CancellationToken.None);
            throw new Exception("FAILED: missing coordinate");
        }
        catch (InvalidOperationException) { Console.WriteLine("PASS: missing coordinate is rejected"); }
        handler.Content = "{\"Action\":\"move_selected_door\",\"Target\":\"15点几米的屋面\"}";
        result = await service.Send(settings, "move this door", false, CancellationToken.None);
        Check(result.Action == "move_selected_door" && result.Target.Contains("屋面"), "model routes paraphrased selected-door requests");
        handler.Content = "{\"Action\":\"execute_code\"}";
        Check((await service.Send(settings, "prepare", false, CancellationToken.None)).Action == "reply",
            "model cannot invoke arbitrary commands");
        await service.Send(settings, "with drawing", false, CancellationToken.None, new[] { "previous", "answer" }, new[] { "drawing.pdf\nDrawing summary" });
        Check(handler.Body.Contains("Drawing summary") && handler.Body.Contains("previous") && !handler.Body.Contains("sample-secret"),
            "drawing summaries and bounded prior messages are sent as text");
        handler.Content = "OK";
        Check((await service.Send(settings, "OK", true, CancellationToken.None)).Text.StartsWith("连接可用"),
            "connection test does not require a JSON action");
        var initialCalls=handler.Calls;
        handler.NextFinish="length"; handler.Content="完成";
        await service.Send(settings,"test",false,CancellationToken.None,session:new AgentSession(null));
        Check(handler.Calls==initialCalls+2 && handler.Body.Contains("8192"),"retry incomplete output before dispatch");
        Check(WallOpenings.Aligned(-1,1.5,6000,0,6000) && !WallOpenings.Aligned(1,3,0,6000,6000) && !WallOpenings.Aligned(1,0,7000,8000,6000),"aligned reversed, offset and disjoint wall tests");
        var independent=new ReferenceCommand{Tool=WallOpenings.Create,Arguments=new Dictionary<string,object>{{"wallId",10},{"widthMm",2400},{"centerMm",2060},{"bottomMm",4200},{"topMm",8100}}};
        Check(WallOpenings.Inspect(independent).Contains("true"),"independent opening requires approval");
        independent.Arguments["topMm"]=4100;
        Reject(()=>WallOpenings.Inspect(independent),"inverted opening rejected");
        Check(WindowCut.IsRepair("这扇窗没切透墙") && !WindowCut.IsRepair("新建一扇窗") && ReferenceTools.SuggestedTools("已有窗没切透").Contains(WindowCut.Preview),"window repair routing");
        Check(WindowCut.Eligible(0,1,true) && !WindowCut.Eligible(0,0,true) && !WindowCut.Eligible(0,.5,true) &&
            !WindowCut.Eligible(.2,1,true) && !WindowCut.Eligible(0,1,false),"window cut excludes empty, partial, blocked host and locked targets");
        Reject(()=>WindowCut.Inspect(new ReferenceCommand{Tool=WindowCut.Cut,Arguments=new Dictionary<string,object>{{"windowId",44},{"wallId",44}}}),"window cannot be target wall");
        var loop=new AgentSession(null);
        int turns=0,queries=0;
        var recovered=await loop.Run(()=>Task.FromResult(++turns<=3?new ModelAction{Action="reference_lookup",Reference=new ReferenceCommand{Tool="filter_elements"}}:new ModelAction{Action="reply",Text="请选窗"}),_=>false,_=>{queries++;return Task.FromResult("[]");},_=>{},CancellationToken.None);
        Check(queries==2 && recovered.Text=="请选窗","repeated lookup prompts replanning without third Revit call");
        Check(BeamLayout.Mismatch(9001,9001,9002,9002,new double[6])==null,"roof beam identity");
        var diff=BeamLayout.Mismatch(9001,9003,9002,123,new[]{0d,0,0,0,0,3900/304.8});
        Check(diff.Contains("9003") && diff.Contains("9002") && diff.Contains("终点") && diff.Contains("3900") && !diff.Contains("起点"),"beam failure reports level, type and signed end error in mm");
        BeamLayout.CheckLevels("在屋面层布置梁，照搬4层","4F","屋面");
        Reject(()=>BeamLayout.CheckLevels("在屋面层布置梁，照搬4层","2F","屋顶"),"reject mistaken 2F and roof top IDs");
        Reject(()=>BeamLayout.CheckLevels("在屋面层布置梁，照搬4层","屋面","4F"),"reject inverted beam direction");
        var session=new AgentSession(new JavaScriptSerializer().Serialize(BeamLayout.Contracts.ToArray()));
        var dsml=new AgentSession(null);
        string wire="<||DSML||invoke name='filter_elements'><||DSML||parameter name='levelName'>4F</||DSML||parameter></||DSML||invoke>";
        Check(dsml.Decode(new ModelClient.Message(),ref wire),"2027 double-pipe DSML syntax");
        var calls=0;
        var reads=0;
        var ct=CancellationToken.None;
        async Task<ModelAction> Ask()
        {
            handler.Native=null;
            switch(++calls)
            {
                case 1: handler.Content="我先读取四层梁\n{\"Action\":\"reference_lookup\",\"Reference\":{\"Tool\":\"get_elements_by_level\",\"Arguments\":{}}}"; break;
                case 2: handler.Content="<｜DSML｜function_calls><｜DSML｜invoke name=\"filter_elements\"><｜DSML｜parameter name=\"levelName\" string=\"true\">4F</｜DSML｜parameter></｜DSML｜invoke></｜DSML｜function_calls>";break;
                case 3:
                    handler.Content="读取并准备复制";
                    handler.Native=new[]{"get_all_levels","preview_beam_layout","replicate_beam_layout","verify"}.Select(x=>new {id="id_"+x,type="function",function=new {name=x,arguments="{}"}}).ToArray();break;
                default: handler.Content="核验结束"; break;
            }
            return await service.Send(settings,"照搬四层梁到屋面",false,ct,session:session);
        }
        Task<ModelAction> RunAgent()=>session.Run(Ask,c=>{
            if(c.Tool=="get_elements_by_level") throw new ArgumentException("无效工具");
            return c.Tool=="replicate_beam_layout";},c=>{reads++;return Task.FromResult("数据_"+c.Tool);},_=>{},ct);
        var proposal=await RunAgent();
        Check(proposal.Reference.Tool=="replicate_beam_layout" && session.Waiting && reads==3 && calls==3,"mixed JSON, invalid tool recovery, DSML, multi-call pause");
        session.Complete("committed_once");
        var done=await RunAgent();
        Check(done.Action=="reply" && reads==4 && calls==4 && handler.Body.Contains("tool_call_id") && handler.Body.Contains("committed_once") && handler.Body.Contains("数据_verify"),"resume after approval and correlate tool receipts");
        var replay=new AgentSession(null);
        Task<ModelAction> Again()=>replay.Run(()=>Task.FromResult(new ModelAction{Action="reference_tool",Reference=new ReferenceCommand{Tool="copy_element"}}),_=>true,_=>Task.FromResult(""),_=>{},ct);
        await Again(); replay.Complete("ok");
        try { await Again(); throw new Exception("replay allowed"); }
        catch(InvalidOperationException e){Check(e.Message.Contains("重复"),"no repeated writes");}
        Check(ReferenceTools.SuggestedTools("屋面布置梁，照搬四层").Contains("preview_beam_layout"),"beam tools discovered");
        Reject(()=>BeamLayout.Inspect(new ReferenceCommand{Tool="replicate_beam_layout",Arguments=new Dictionary<string,object>{{"sourceLevelId",1},{"targetLevelId",2}}}),"require preview fingerprint");

    }

    private static void RenderUi(string output)
    {
        using var panel = new Workbench(() => throw new InvalidOperationException("Rendering must not build the index."));
        const int width = 430;
        const int height = 760;
        var names = new[] { "chat", "tools", "work", "details", "api" };
        for (var i = 0; i < names.Length; i++)
        {
            panel.ShowPreview(names[i]);
            panel.Measure(new System.Windows.Size(width, height));
            panel.Arrange(new System.Windows.Rect(0, 0, width, height));
            panel.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, names[i] + ".png"));
            png.Save(stream);
        }
        Check(true, "default chat and four drill-down pages render in a narrow dock");
    }

    private sealed class FakeCompletion : HttpMessageHandler
    {
        internal string NextFinish;
        internal object Native;
        internal string Content;
        internal string Body;
        internal string Authority;
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var finish=NextFinish; NextFinish=null;
            Body = await request.Content.ReadAsStringAsync();
            Authority = request.Headers.Authorization?.Parameter;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(new JavaScriptSerializer().Serialize(new
                {
                    choices = new[] { new { finish_reason=finish,message = new { content = Content, tool_calls = Native } } }
                }), Encoding.UTF8, "application/json")
            };
        }
    }

    private static string Request(string pid, string json)
    {
        using var pipe = new NamedPipeClientStream(".", "BimBatch2024." + pid, PipeDirection.InOut);
        pipe.Connect(8000);
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        writer.WriteLine(json);
        return reader.ReadLine();
    }
}

[Transaction(TransactionMode.Manual)]
public sealed class RealRevitSmoke : IExternalCommand
{
    public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
    {
        var ui = data.Application;
        var location = Path.GetDirectoryName(typeof(RealRevitSmoke).Assembly.Location);
        var result = Path.Combine(location, "revit-smoke.json");
        var log = new List<string>();
        Document project = null;
        Document family = null;
        var passed = false;
        try
        {
            log.Add("revit=" + ui.Application.VersionBuild);
            if (ui.Application.VersionNumber != "2024") throw new InvalidOperationException("Expected Revit 2024");
            var libraryRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT 2024");
            var productionIndex = Application.Library;
            var indexCount = productionIndex.Ensure(true);
            log.Add("indexCount=" + indexCount);
            var template = Path.Combine(libraryRoot, "Templates", "Default_M_CHS.rte");
            project = ui.Application.NewProjectDocument(template);
            var level = new FilteredElementCollector(project).OfClass(typeof(Level)).Cast<Level>()
                .OrderBy(candidate => candidate.Elevation).FirstOrDefault();
            if (level == null)
            {
                using var setup = new Transaction(project, "Smoke level");
                setup.Start();
                level = Level.Create(project, 0);
                setup.Commit();
            }
            var fixtureRoot = Path.Combine(location, "smoke-family");
            Directory.CreateDirectory(fixtureRoot);
            var familyPath = Path.Combine(fixtureRoot, "批量验收构件.rfa");
            var templateRoot = Path.Combine(libraryRoot, "Family Templates");
            var stagedTemplates = Path.Combine(Path.GetTempPath(), "BimBatch2024OfficialContent", "extracted",
                "C", "A", "RVT", "Family Templates", "Chinese");
            var familyTemplate = new[] { templateRoot, stagedTemplates }.Where(Directory.Exists)
                .SelectMany(folder => Directory.EnumerateFiles(folder, "*.rft", SearchOption.AllDirectories))
                .FirstOrDefault(file => new[] { "公制常规模型", "Metric Generic Model" }
                    .Contains(Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase));
            if (familyTemplate == null) throw new FileNotFoundException("Generic Model family template required for the scratch fixture.");
            family = ui.Application.NewFamilyDocument(familyTemplate);
            using (var transaction = new Transaction(family, "Smoke family"))
            {
                transaction.Start();
                family.FamilyManager.NewType("标准");
                transaction.Commit();
            }
            family.SaveAs(familyPath, new SaveAsOptions { OverwriteExistingFile = true });
            family.Close(false);
            family = null;
            var fixture = new FamilyIndex(fixtureRoot, Path.Combine(location, "test-index.sqlite"));
            var hit = fixture.Search("批量验收").Single();
            var job = Input.Validate(new BatchRequest { BatchId = "full-smoke",
                Rows = Enumerable.Range(1, 200).Select(i => new Placement { Key = i.ToString(), Level = level.Name,
                    Family = hit.Name, Type = "标准", AssetId = hit.AssetId, X = i * 650, Y = 1250 }).ToList() });
            var hits = fixture.Find(new[] { hit.AssetId });
            var stopwatch = Stopwatch.StartNew();
            var preview = Executor.Prepare(project, job, fixture, hits);
            Checks.Check(preview.Ready && preview.Rows.All(row => row.Result.Status == "pending_load"), "first preview");
            var batch = Executor.Apply(preview, fixture);
            log.Add("elapsed200Ms=" + stopwatch.ElapsedMilliseconds);
            if (!batch.Committed) throw new InvalidOperationException(string.Join(" | ", batch.Warnings.Concat(batch.Rows.Select(r => r.Message).Distinct())));
            Checks.Check(batch.Rows.Count(row => row.Status == "created") == 200, "created 200 elements");
            foreach (var row in batch.Rows)
            {
                var instance = (FamilyInstance)project.GetElement(new ElementId(row.ElementId));
                var point = (LocationPoint)instance.Location;
                Checks.Check(Math.Abs(point.Point.X * 304.8 - int.Parse(row.Key) * 650) < .1 &&
                    Math.Abs(point.Point.Y * 304.8 - 1250) < .1 && instance.Symbol.Name == "标准", "readback " + row.Key);
            }
            log.Add("createdAndReadBack=200");
            var repeated = Executor.Apply(Executor.Prepare(project, job, fixture, hits), fixture);
            Checks.Check(repeated.Rows.All(row => row.Status == "existing"), "rerun did not duplicate");
            log.Add("replayExisting=200");
            var bad = Input.Validate(new BatchRequest { BatchId = "blocked", Rows = new List<Placement>
                { new Placement { Key = "bad", Level = "Missing", AssetId = hit.AssetId } } });
            Checks.Check(!Executor.Apply(Executor.Prepare(project, bad, fixture, hits), fixture).Committed, "blocked row");
            log.Add("blockedBadLevel=true");

            var hostTest = TryOfficialDoor(project, level, productionIndex, log);
            log.Add("officialDoorTest=" + hostTest);
            passed = true;
            File.WriteAllText(result, new JavaScriptSerializer().Serialize(new { ok = true, checks = log }), Encoding.UTF8);
        }
        catch (Exception ex)
        {
            File.WriteAllText(result, new JavaScriptSerializer().Serialize(new { ok = false, checks = log, error = ex.ToString() }), Encoding.UTF8);
        }
        finally
        {
            family?.Close(false);
            project?.Close(false);
        }
        return passed ? Result.Succeeded : Result.Failed;
    }

    private static bool TryOfficialDoor(Document project, Level level, FamilyIndex index, List<string> log)
    {
        var candidates = index.Search("单扇门", limit: 30);
        if (candidates.Count == 0) candidates = index.Search("单扇", limit: 30);
        foreach (var candidate in candidates.Where(item => !item.HasTypeCatalog))
        {
            string type;
            using (var inspect = project.Application.OpenDocumentFile(index.LocalPath(candidate)))
            {
                if (inspect.OwnerFamily.FamilyCategory.Id.Value != (long)BuiltInCategory.OST_Doors ||
                    inspect.OwnerFamily.FamilyPlacementType != FamilyPlacementType.OneLevelBasedHosted)
                {
                    inspect.Close(false);
                    continue;
                }
                type = inspect.FamilyManager.Types.Cast<FamilyType>().FirstOrDefault()?.Name;
                inspect.Close(false);
            }
            if (string.IsNullOrEmpty(type)) continue;
            Wall wall;
            using (var transaction = new Transaction(project, "Smoke wall"))
            {
                transaction.Start();
                var z = level.ProjectElevation;
                wall = Wall.Create(project, Line.CreateBound(new XYZ(0, 0, z), new XYZ(32, 0, z)), level.Id, false);
                transaction.Commit();
            }
            var request = Input.Validate(new BatchRequest { BatchId = "official-door", Rows = new List<Placement>
                { new Placement { Key = "door", Level = level.Name, AssetId = candidate.AssetId,
                    Type = type, X = 3050, Y = 0, WallId = wall.Id.Value } } });
            var hits = index.Find(new[] { candidate.AssetId });
            var output = Executor.Apply(Executor.Prepare(project, request, index, hits), index);
            if (!output.Committed)
                throw new InvalidOperationException(string.Join(" | ", output.Warnings.Concat(output.Rows.Select(row => row.Message))));
            var instance = project.GetElement(new ElementId(output.Rows.Single().ElementId)) as FamilyInstance;
            Checks.Check(instance?.Host?.Id == wall.Id && instance.Symbol.Name == type, "official Chinese door host and symbol");
            log.Add("door=" + candidate.Name + " / " + type);
            return true;
        }
        return false;
    }
}
