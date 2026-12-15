using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Data;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace BimBatch2024;

internal sealed partial class Workbench : UserControl, IDisposable
{
    private readonly Func<FamilyIndex> library;
    private readonly IWorkbenchHost host;
    private readonly ModelClient modelClient = new ModelClient();
    private ModelSettings modelSettings;
    private CancellationTokenSource modelRequest;
    private readonly ContentControl body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly Dictionary<string, UIElement> views = new Dictionary<string, UIElement>();
    private readonly TextBlock pageTitle = Title("BIM 建模助手", 16);
    private readonly StackPanel feed = new StackPanel();
    private readonly TextBox prompt = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 51,
        MaxHeight = 130, BorderThickness = new Thickness(0), Padding = new Thickness(4),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly WrapPanel chips = new WrapPanel();
    private readonly List<DrawingAttachment> attachments = new List<DrawingAttachment>();
    private readonly TextBlock attachmentNote = Copy("");
    private readonly List<string> recent = new List<string>();
    private ScrollViewer conversationScroll;
    private Button back, toolsButton, pendingDoor;
    private string current;
    private bool hasMessages;
    private readonly TextBox query = new TextBox { MinWidth = 125 };
    private readonly TextBox batchId = new TextBox { MinWidth = 124 };
    private readonly TextBox endpoint = new TextBox();
    private readonly TextBox model = new TextBox();
    private readonly PasswordBox key = new PasswordBox();
    private readonly CheckBox clearKey = new CheckBox { Content = "清除已保存的密钥" };
    private readonly ListBox matches = new ListBox { MaxHeight = 160, MinHeight = 32, DisplayMemberPath = "Name" };
    private readonly TextBlock status = Copy("导入 CSV 或接收任务后，先预检，再提交整批。");
    private readonly TextBlock apiStatus = Copy("模型未配置。");
    private readonly TextBlock apiResult = Copy("");
    private readonly TextBox report = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 76, MaxHeight = 185 };
    private readonly DataGrid rows = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false,
        CanUserAddRows = false, CanUserDeleteRows = false, MinHeight = 100, MaxHeight = 335 };
    private readonly DataGrid typeGrid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false,
        CanUserAddRows = false, MinHeight = 40, MaxHeight = 240, Visibility = Visibility.Collapsed };
    private Button preview, apply, cancel;
    private List<Placement> imported;
    private Plan prepared;
    private NativePlan nativePlan;
    private NativePreview preparedNative;
    private ReferenceCommand referenceCommand;
    private string referenceDocumentToken;
    private string chatDocumentToken;
    private bool chatTaskPending;
    private int chatProposalVersion;
    private (string Token, string Text) lastExecution;
    private Func<Task> pendingDoorAction;
    private (string Token, string Title)? preparedReference;
    private Plan resultPlan;
    private QueuedJob agentJob;
    private bool busy, disposed, settingsLoaded;

    internal Workbench(Func<FamilyIndex> library, IWorkbenchHost host = null)
    {
        this.library = library;
        this.host = host;
        Background = ColorBrush("#F3F7F8");
        Foreground = ColorBrush("#162138");
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 13;
        var frame = new DockPanel { LastChildFill = true };
        var header = new DockPanel { Margin = new Thickness(13, 12, 13, 7), LastChildFill = true };
        toolsButton = MakeButton("工具  ···", () => Navigate("tools"));
        DockPanel.SetDock(toolsButton, Dock.Right);
        header.Children.Add(toolsButton);
        back = MakeButton("‹ 返回", () => Navigate(current == "tools" ? "chat" : "tools"));
        DockPanel.SetDock(back, Dock.Left);
        header.Children.Add(back);
        var titleStack = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
        pageTitle.Margin = new Thickness(0, 0, 0, 2);
        titleStack.Children.Add(pageTitle);
        apiStatus.Foreground = ColorBrush("#566580");
        apiStatus.FontSize = 11;
        apiStatus.Margin = new Thickness(0, 0, 0, 0);
        titleStack.Children.Add(apiStatus);
        header.Children.Add(titleStack);
        DockPanel.SetDock(header, Dock.Top);
        frame.Children.Add(header);
        frame.Children.Add(body);
        Content = frame;
        views["chat"] = BuildChat();
        views["tools"] = BuildTools();
        views["work"] = Scroll(BuildWork());
        views["details"] = Scroll(BuildDetails());
        views["api"] = Scroll(BuildSettings());
        Navigate("chat");
        Loaded += (_, __) => LoadSettings();
        batchId.TextChanged += (_, __) => { prepared = null; preparedNative = null; UpdateButtons(); };
        UpdateButtons();
    }

    private UIElement BuildChat()
    {
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        conversationScroll = new ScrollViewer { Content = feed, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        panel.Children.Add(conversationScroll);
        BuildWelcome();

        var composer = new Border { Background = Brushes.White, BorderBrush = ColorBrush("#BCD2D3"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(10, 8, 10, 7),
            Margin = new Thickness(14, 6, 14, 13) };
        Grid.SetRow(composer, 1);
        var contents = new StackPanel();
        composer.Child = contents;
        contents.Children.Add(chips);
        var input = new Grid();
        input.Children.Add(prompt);
        var empty = Copy("输入建模指令…");
        empty.Foreground = ColorBrush("#68738B");
        empty.Margin = new Thickness(5, 4, 0, 0);
        empty.IsHitTestVisible = false;
        input.Children.Add(empty);
        prompt.TextChanged += (_, __) => empty.Visibility = prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        contents.Children.Add(input);
        prompt.ToolTip = "输入建模要求。Enter 发送，Shift+Enter 换行。";
        prompt.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
            e.Handled = true;
            Send();
        };
        var footer = new DockPanel { Margin = new Thickness(1, 4, 0, 0), LastChildFill = false };
        contents.Children.Add(footer);
        var clip = IconButton("附加 PDF 或 DWG", "M8,13 L15,6 C17,4 20,7 18,9 L10,17 C7,20 3,16 6,13 L15,4", Attach);
        System.Windows.Automation.AutomationProperties.SetName(clip, "附加 PDF 或 DWG");
        DockPanel.SetDock(clip, Dock.Left);
        footer.Children.Add(clip);
        DockPanel.SetDock(modePicker,Dock.Left);
        footer.Children.Add(modePicker);
        modePicker.SelectionChanged+=(_,__)=>{if(modePicker.SelectedIndex==2){DiscardDoor();if(pendingLocal!=null)InvalidateChatProposal();}};
        var send = MakeButton("发送  ↑", Send, true);
        DockPanel.SetDock(send, Dock.Right);
        footer.Children.Add(send);
        cancel = MakeButton("停止", () => modelRequest?.Cancel(), bypassBusy: true);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        attachmentNote.Visibility = Visibility.Collapsed;
        attachmentNote.Foreground = ColorBrush("#5C647B");
        attachmentNote.FontSize = 11;
        contents.Children.Add(attachmentNote);
        panel.Children.Add(composer);
        return panel;
    }

    private void BuildWelcome()
    {
        var intro = new StackPanel { Margin = new Thickness(20, 24, 20, 8) };
        intro.Children.Add(new Border { Background = ColorBrush("#DDF4EF"), CornerRadius = new CornerRadius(12),
            Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = "B", Foreground = ColorBrush("#087974"), FontSize = 23, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        var title = Title("从哪里开始？", 22);
        title.Margin = new Thickness(0, 13, 0, 3);
        intro.Children.Add(title);
        var description = Copy("查族、检查构件或准备建模任务。复杂图纸请在「外部协作」中关联索引。");
        description.Foreground = ColorBrush("#626A80");
        intro.Children.Add(description);
        var presets = new StackPanel { Margin = new Thickness(0, 13, 0, 0) };
        var suggestions = new[]
        {
            ("检查选中的窗", "检查选中窗的洞口"),
            ("隔离梁和柱", "隔离梁和柱"),
            ("查找防火门", "查族 防火门"),
            ("准备一批构件", "帮我准备一个批量放置任务，先问我需要的楼层、族类型和坐标。")
        };
        foreach (var item in suggestions)
        {
            var button = MakeButton(item.Item1 + "  ↗", () => { prompt.Text = item.Item2; prompt.Focus(); prompt.CaretIndex = prompt.Text.Length; });
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 0, 0, 7);
            presets.Children.Add(button);
        }
        intro.Children.Add(presets);
        feed.Children.Add(intro);
    }

    private UIElement BuildTools()
    {
        var page = Page();
        var card = Card(page, "建模工具");
        foreach (var entry in new[] { ("查族与批量任务", "work"), ("结果与明细", "details"), ("API 设置", "api") })
        {
            var button = MakeButton(entry.Item1 + "  ›", () => Navigate(entry.Item2));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            card.Children.Add(button);
        }
        return Scroll(page);
    }

    private void Navigate(string route)
    {
        current = route;
        body.Content = views[route];
        back.Visibility = route == "chat" ? Visibility.Collapsed : Visibility.Visible;
        toolsButton.Visibility = route == "chat" ? Visibility.Visible : Visibility.Collapsed;
        pageTitle.Text = route == "chat" ? "BIM 建模助手" : route == "tools" ? "工具" :
            route == "work" ? "查族与批量任务" : route == "details" ? "结果与明细" : "API 设置";
        apiStatus.Visibility = route == "chat" ? Visibility.Visible : Visibility.Collapsed;
        if (route == "api") LoadSettings();
    }

    internal void ShowPreview(string route) => Navigate(route);

    private TextBlock AddMessage(string text, bool isUser)
    {
        if (!hasMessages) { feed.Children.Clear(); hasMessages = true; }
        var line = Copy(text);
        line.Margin = new Thickness(0);
        line.Foreground = ColorBrush(isUser ? "#292448" : "#182236");
        var bubble = new Border { Padding = new Thickness(12, 9, 12, 9), MaxWidth = 600,
            Margin = isUser ? new Thickness(48, 0, 0, 0) : new Thickness(0, 0, 20, 0),
            CornerRadius = new CornerRadius(13),
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Background = isUser ? ColorBrush("#E2F4F0") : Brushes.White,
            BorderBrush = ColorBrush("#E3E6F0"), BorderThickness = new Thickness(1), Child = line };
        var sender = Copy(isUser ? "你" : "BIM 建模助手");
        sender.Foreground = ColorBrush("#68728B");
        sender.Margin = new Thickness(0, 0, 0, 4);
        sender.FontSize = 11;
        sender.HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var group = new StackPanel { Margin = new Thickness(14, 10, 14, 5) };
        group.Children.Add(sender);
        group.Children.Add(bubble);
        feed.Children.Add(group);
        while (feed.Children.Count > 60) feed.Children.RemoveAt(0);
        conversationScroll.ScrollToEnd();
        return line;
    }

    private void FillChips()
    {
        chips.Children.Clear();
        foreach (var file in attachments)
        {
            var safeName = file.Name.Length > 27 ? file.Name.Substring(0, 24) + "…" : file.Name;
            var button = MakeButton(safeName + "  ×", () => { attachments.Remove(file); FillChips(); });
            button.ToolTip = "移除 " + file.Name;
            chips.Children.Add(button);
        }
        Note(attachments.Count == 0 ? "" : "发送后，图纸摘要将交给已配置的模型。");
    }

    private void Note(string text)
    {
        attachmentNote.Text = text;
        attachmentNote.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Attach()
    {
        var picker = new OpenFileDialog { Filter = "图纸 (*.pdf;*.dwg)|*.pdf;*.dwg|PDF (*.pdf)|*.pdf|DWG (*.dwg)|*.dwg",
            CheckFileExists = true, Multiselect = true };
        if (picker.ShowDialog() != true) return;
        foreach (var selected in picker.FileNames)
        {
            if (attachments.Count == 3) { Note("每条消息最多 3 个文件。"); break; }
            try
            {
                var item = new DrawingAttachment(selected);
                if (!attachments.Any(file => string.Equals(file.Path, item.Path, StringComparison.OrdinalIgnoreCase))) attachments.Add(item);
                FillChips();
            }
            catch (Exception ex) { Note(ex.Message); }
        }
    }

    private Button IconButton(string tooltip, string geometry, Action action)
    {
        var icon = new Path { Data = Geometry.Parse(geometry), Stroke = ColorBrush("#445374"), StrokeThickness = 1.7,
            Stretch = Stretch.Uniform, Width = 17, Height = 17, SnapsToDevicePixels = true };
        var button = MakeButton(tooltip, action);
        button.Content = icon;
        button.ToolTip = tooltip;
        return button;
    }

    private StackPanel BuildWork()
    {
        var page = Page();
        var catalog = Card(page, "中文族库");
        var search = Bar(catalog);
        search.Children.Add(query);
        Button(search, "查族", () => Run(() => Search(query.Text)));
        query.KeyDown += (_, e) => { if (e.Key == Key.Enter) Run(() => Search(query.Text)); };
        catalog.Children.Add(matches);
        var familyButtons = Bar(catalog);
        Button(familyButtons, "复制族编号", () =>
        {
            if (matches.SelectedItem is FamilyHit hit) Clipboard.SetText(hit.AssetId);
        });
        Button(familyButtons, "查看类型", ShowTypes);
        var task = Card(page, "批量任务");
        task.Children.Add(Copy("批次编号"));
        task.Children.Add(batchId);
        var imports = Bar(task);
        Button(imports, "导入 CSV", Import);
        Button(imports, "导入建模计划", ImportNative);
        Button(imports, "接收 Agent 任务", ImportAgent);
        var actions = Bar(task);
        preview = Button(actions, "预检", Preview);
        apply = Button(actions, "执行整批", Execute, true);
        Button(actions, "结果明细", () => Navigate("details"));
        task.Children.Add(status);
        return page;
    }

    private StackPanel BuildDetails()
    {
        var page = Page();
        var table = Card(page, "批量结果");
        foreach (var col in new[] { ("编号", "Key", 70), ("状态", "Status", 94), ("说明", "Message", 230), ("元素 ID", "ElementId", 90) })
            rows.Columns.Add(new DataGridTextColumn { Header = col.Item1, Binding = new Binding(col.Item2), Width = col.Item3 });
        table.Children.Add(rows);
        Button(Bar(table), "定位选中构件", Locate);
        table.Children.Add(report);
        var types = Card(page, "族类型与参数");
        types.Children.Add(typeGrid);
        return page;
    }

    private StackPanel BuildSettings()
    {
        var page = Page();
        var api = Card(page, "OpenAI 兼容 API");
        api.Children.Add(Copy("服务地址（填写你自己的 OpenAI 兼容 API 地址）"));
        api.Children.Add(endpoint);
        api.Children.Add(Copy("模型名"));
        api.Children.Add(model);
        api.Children.Add(Copy("API 密钥。留空保留已有密钥。"));
        api.Children.Add(key);
        api.Children.Add(clearKey);
        var actions = Bar(api);
        Button(actions, "保存设置", SaveSettings, true);
        Button(actions, "测试连接", TestConnection);
        api.Children.Add(apiResult);
        api.Children.Add(Copy("发送建模指令时发送内容包含本次指令、近期对话和所选图纸的本地提取摘要。CSV、族文件和原始图纸留在本机。"));
        var catalog = Card(page, "族库维护");
        Button(Bar(catalog), "重建本地索引", () => Run(async () =>
        {
            var count = await Task.Run(() => library().Ensure(true));
            apiResult.Text = status.Text = $"已重新索引 {count} 个 RFA。";
        }));
        return page;
    }

    private void LoadSettings()
    {
        if (settingsLoaded) return;
        try
        {
            modelSettings = ModelSettings.Load() ?? new ModelSettings();
            endpoint.Text = modelSettings.Endpoint ?? "";
            model.Text = modelSettings.Model ?? "";
            apiStatus.Text = string.IsNullOrEmpty(modelSettings.Model) ? "离线工作台 · 模型未配置" : "已配置 · " + modelSettings.Model;
            settingsLoaded = true;
        }
        catch { apiResult.Text = "无法读取已保存的模型设置，可以重新填写并保存。"; }
    }

    private ModelSettings SettingsFromFields() => ModelSettings.Create(endpoint.Text, model.Text, key.Password, modelSettings, clearKey.IsChecked == true);
    private void SaveSettings() => Run(() =>
    {
        var draft = SettingsFromFields();
        draft.Save();
        modelSettings = draft;
        settingsLoaded = true;
        key.Clear();
        clearKey.IsChecked = false;
        apiStatus.Text = "已配置 · " + draft.Model;
        apiResult.Text = "设置已保存。可点击“测试连接”验证。";
        return Task.CompletedTask;
    });

    private void TestConnection() => Run(async () =>
    {
        var draft = SettingsFromFields();
        apiResult.Text = "正在测试连接…";
        try { apiResult.Text = (await modelClient.Send(draft, "OK", true, CancellationToken.None)).Text; }
        catch (Exception ex) { apiResult.Text = ex.Message; }
    });

    private void Send() => Run(async () =>
    {
        var input = prompt.Text.Trim();
        if (input.Length == 0 && attachments.Count == 0) return;
        if (input.Length > 4000) { AddMessage("单条建模指令最多 4,000 个字符。", false); return; }
        var mode=(SidebarMode)modePicker.SelectedIndex;
        if(mode==SidebarMode.AutoOnce)modePicker.SelectedIndex=0;
        var decision = attachments.Count == 0 ? ReferenceTools.ChatDecision(input) : null;
        if (decision != null)
        {
            if(mode==SidebarMode.ReadOnly&&decision=="confirm"){AddMessage("只读模式不能确认写入。",false);return;}
            AddMessage(input, true);
            prompt.Clear();
            if (pendingDoorAction != null)
            {
                var door = pendingDoorAction;
                DiscardDoor();
                if (decision == "confirm") await door();
                else AddMessage("已取消移动门的提案。", false);
            }
            else if (chatTaskPending)
            {
                if (decision == "confirm") await ConfirmChatProposal(chatProposalVersion);
                else
                {
                    if(pendingLocal!=null){InvalidateChatProposal();AddMessage("已取消本地任务。",false);return;}
                    InvalidateChatProposal();
                    referenceCommand = null;
                    nativePlan = null;
                    imported = null;
                    preparedReference = null;
                    preparedNative = null;
                    prepared = null;
                    AddMessage("已取消当前提案。", false);
                }
            }
            else AddMessage("当前没有待确认的聊天提案。", false);
            return;
        }
        if (chatTaskPending)
        {
            bool localOnly=pendingLocal!=null;
            InvalidateChatProposal();
            if(!localOnly){
            referenceCommand=null; nativePlan=null; imported=null;
            preparedReference=null; preparedNative=null; prepared=null;
            }
        }
        if(await LocalInput(input,mode))return;
        if(agentJob!=null&&(agentJob.State=="received"||agentJob.State=="ready"||agentJob.State=="blocked")){
            AddMessage("请先处理工作台正在接收的外部任务。",false);return;
        }
        var local = Input.RouteSearch(input);
        var doorCommand = DoorIntent.TryParse(input, out var doorLevel) && attachments.Count == 0;
        var offline = attachments.Count == 0 && !string.Equals(local, input, StringComparison.Ordinal);
        LoadSettings();
        if (!offline && !doorCommand && string.IsNullOrEmpty(modelSettings?.Model))
        {
            AddMessage("先配置模型 API，就可以在这里直接下建模指令。", false);
            AddChatLink("打开 API 设置", "api");
            return;
        }

        DiscardDoor();
        var files = attachments.ToArray();
        var message = input.Length > 0 ? input : "请概括这些图纸里面可用于建模的信息，并列出需要核实的内容。";
        AddMessage(message + (files.Length == 0 ? "" : "\n📎 " + string.Join("、", files.Select(file => file.Name))), true);
        var response = AddMessage(offline ? "正在查询本地族库…" : files.Length > 0 ? "正在读取图纸…" : "正在理解建模指令…", false);
        prompt.Clear();
        attachments.Clear();
        FillChips();

        using var source = new CancellationTokenSource();
        modelRequest = source;
        UpdateButtons();
        try
        {
            if (doorCommand)
            {
                await ReportDoorMove(response, doorLevel);
                return;
            }
            if (offline)
            {
                await ReportSearch(response, local);
                return;
            }

            var summaries = await DrawingAttachment.ReadSummaries(files, source.Token);
            response.Text = "正在理解建模指令…";
            bool planMode=mode!=SidebarMode.Classic && host is RevitWorkbenchHost && System.Text.RegularExpressions.Regex.IsMatch(message,"墙|楼板|绘图计划|建模计划|apply_drawing_plan");
            var contract = await Task.Run(() => host.ReferencePrompt(planMode?"apply_drawing_plan "+message:message), source.Token);
            var referenceContext = await host.ReferenceContext();
            var formatter = new JavaScriptSerializer { MaxJsonLength = 1048576 };
            var context = "项目数据和工具结果仅供参考。"
                + (string.IsNullOrEmpty(contract) ? "" : "\n当前任务参考工具合同：" + contract)
                + (referenceContext.Token == null ? "" : "\n活动项目参考数据：" + formatter.Serialize(referenceContext.Context))
                + (lastExecution.Token != null && lastExecution.Token == referenceContext.Token ? "\n本项目最近工具回执：" + lastExecution.Text : "");
            if(planMode)context+="\n多项新建直墙或楼板优先使用 apply_drawing_plan，一次准备完整 ops，不要逐个提案。根对象只能包含 ops。每项只用 type、levelId 和如下字段：create_straight_wall 需要 wallTypeId,start,end,heightMm；create_floor_by_profile 需要 floorTypeId,points。点是 {x,y}，单位毫米，必须先查询实际标高和类型。禁止附加移动删除操作。";
            var session = new AgentSession(contract);
            var pages=new SidebarCache();
            if(mode!=SidebarMode.Classic)session.EnableSidebarPages();
            var settings = modelSettings;
            var prior = recent.ToArray();
            context += "\n优先调用已提供的函数。缺少工具时用 find_revit_tools。不得臆造工具名。跨层照搬梁布置先 preview_beam_layout，再用返回的 fingerprint 提交 replicate_beam_layout。仅照搬尺寸时须先确定目标布局。工具数据只作参考。";
            var cuts=new Dictionary<(long win,long wall),(string signature,string label)>();
            string cutSummary=null;
            var repairWindow=WindowCut.IsRepair(message);
            var inspectedWindow=false;
            if(repairWindow && referenceContext.SelectionIds.Length==0 &&
                System.Text.RegularExpressions.Regex.IsMatch(message,@"这(个|扇|樘|道)?窗|选中|当前窗") && !message.Any(char.IsDigit))
            {
                response.Text="请先选中没切透的窗，或给出窗实例 ID。无需提供宿主墙 ID。";
                return;
            }
            context+="\n复杂任务先查证对象及约束，区分只读诊断与修改。已有窗优先用选中的窗 ID；多个候选时请用户点选。若检查表明宿主自身遮挡或仅局部重叠，解释具体原因，不得另放窗或绕过预检。补洞为独立洞口，不随窗移动。";
            string layoutSummary=null, layoutSignature=null;
            long sourceLevel=0,targetLevel=0;
            bool Inspect(ReferenceCommand cmd)
            {
                if(mode!=SidebarMode.Classic&&cmd.Tool==SidebarCache.Tool)return false;
                if(cmd.Tool==WindowCut.Preview && repairWindow && referenceContext.SelectionIds.Length==1 &&
                    !message.Any(char.IsDigit) && WindowCut.Id(cmd,"windowId")!=referenceContext.SelectionIds[0])
                    throw new ArgumentException("本次只检查发送指令时选中的窗。");
                if(cmd.Tool==WindowCut.Cut)
                {
                    var win=WindowCut.Id(cmd,"windowId");
                    var wall=WindowCut.Id(cmd,"wallId");
                    if(!cuts.TryGetValue((win,wall),out var info))
                        throw new ArgumentException("请先检查同一窗，只有 eligible=true 的邻墙允许补洞。");
                    cmd.WindowSignature=info.signature;
                    cutSummary=info.label;
                }
                if (cmd.Tool == "temporary_view_control" && referenceContext.ViewId > 0)
                {
                    var args = cmd.Arguments ??= new Dictionary<string,object>();
                    args["viewId"] = referenceContext.ViewId;
                    if (args.TryGetValue("target_scope",out var scope) && scope as string == "CURRENT_SELECTION")
                    {
                        if (referenceContext.SelectionIds.Length == 0) throw new ArgumentException("没有选中构件");
                        args["target_scope"]="SPECIFIC_IDS";
                        args["element_ids"]=referenceContext.SelectionIds;
                    }
                }
                if(mode!=SidebarMode.Classic&&string.Equals(cmd.Tool?.Trim(),"apply_drawing_plan",StringComparison.OrdinalIgnoreCase)){cmd.Tool="apply_drawing_plan";DrawingGuard.Validate(formatter.Serialize(cmd.Arguments));}
                var check = formatter.Deserialize<Dictionary<string,object>>(host.PreviewReference(cmd));
                if(cmd.Tool=="replicate_beam_layout" && (layoutSignature==null ||
                    !layoutSignature.Equals((string)cmd.Arguments["fingerprint"],StringComparison.OrdinalIgnoreCase) ||
                    sourceLevel!=Convert.ToInt64(cmd.Arguments["sourceLevelId"]) || targetLevel!=Convert.ToInt64(cmd.Arguments["targetLevelId"])))
                    throw new ArgumentException("需先按正确楼层调用 preview_beam_layout 并使用同一签名。");
                var write=!(check.TryGetValue("approvalRequired",out var needed) && needed is false);
                if(write && repairWindow && cmd.Tool!=WindowCut.Cut && cmd.Tool!=WallOpenings.Create) throw new ArgumentException("已有窗诊断只允许检查和补切相邻墙，不得另建或删除构件。");
                return write;
            }
            async Task<string> ReadTool(ReferenceCommand cmd)
            {
                if(mode!=SidebarMode.Classic&&cmd.Tool==SidebarCache.Tool)return pages.Read(cmd.Arguments);
                if (cmd.Tool == "find_revit_tools")
                {
                    if (!cmd.Arguments.TryGetValue("query",out var term) || !(term is string query) || query.Length>200) throw new ArgumentException("需要查询关键词");
                    var definitions = await Task.Run(()=>host.ReferencePrompt(query));
                    session.Add(definitions);
                    return definitions ?? "没有匹配工具，换关键词或询问用户。";
                }
                var token = RequireChatDocument(referenceContext.Token);
                async Task<object> ReadOnce()=>cmd.Tool=="__native" ? await host.QueryNative((NativeQuery)cmd.Arguments["query"],token) : await host.CallReference(cmd,token,false);
                object data;
                try{data=await ReadOnce();}
                catch(BridgeCallException ex) when(ex.Code=="host_busy"&&mode!=SidebarMode.Classic){
                    await Task.Delay(400);data=await ReadOnce();
                }
                report.Text = formatter.Serialize(data);
                if(cmd.Tool==WallOpenings.Estimate) inspectedWindow=true;
                if(cmd.Tool==WindowCut.Preview)
                {
                    inspectedWindow=true;
                    var preview=(Dictionary<string,object>)formatter.DeserializeObject(report.Text);
                    long win=Convert.ToInt64(preview["windowId"]);
                    foreach(var k in cuts.Keys.Where(k=>k.win==win).ToArray()) cuts.Remove(k);
                    foreach(var row in ((object[])preview["walls"]).Cast<Dictionary<string,object>>())
                    {
                        if(!(row["eligible"] is true)) continue;
                        long wall=Convert.ToInt64(row["wallId"]);
                        var structural=row["structural"] is true?"（结构墙）":"";
                        cuts[(win,wall)]=((string)row["signature"],$"窗 {win} · 宿主 {preview["hostId"]} 不动。给邻墙 {wall}{structural} 补开 {preview["widthMm"]} × {preview["heightMm"]} mm 独立洞口，不随窗移动。");
                    }
                    var seenWalls=((object[])preview["walls"]).Cast<Dictionary<string,object>>().ToArray();
                    var labels=string.Join("、",seenWalls.Select(w=>w["wallId"]+"（遮挡 "+w["blockedPercent"]+"%）"));
                    foreach(var row in seenWalls) row.Remove("signature");
                    report.Text=formatter.Serialize(preview);
                    AddMessage($"窗 {win} · 宿主 {preview["hostId"]} · 宿主残留 {preview["hostBlockedPercent"]}%\n"+
                        (labels.Length==0?"相邻平行直墙中未查到遮挡。":"遮挡墙 "+labels),false);
                    AddChatLink("查看窗洞检查结果","details");
                }
                if(cmd.Tool=="preview_beam_layout")
                {
                    layoutSignature=null;
                    var preview=formatter.Deserialize<Dictionary<string,object>>(report.Text);
                    var from=(string)preview["source"];
                    var to=(string)preview["target"];
                    BeamLayout.CheckLevels(message,from,to);
                    sourceLevel=Convert.ToInt64(cmd.Arguments["sourceLevelId"]);
                    targetLevel=Convert.ToInt64(cmd.Arguments["targetLevelId"]);
                    layoutSignature=(string)preview["fingerprint"];
                    layoutSummary=$"复制 {preview["count"]} 根直线梁 · {from} ({sourceLevel}) → {to} ({targetLevel})。保留平面位置、类型和相对高度。";
                }
                return mode==SidebarMode.Classic ? report.Text : pages.Compact(report.Text);
            }
            async Task Continue(CancellationToken ct)
            {
                var action = await session.Run(()=>modelClient.Send(settings,message,false,ct,prior,summaries,context,session),
                    Inspect,ReadTool,progress=>response.Text=progress,ct);
                ct.ThrowIfCancellationRequested();
                if(repairWindow && (action.Action=="stage" || action.Action=="native_plan" || action.Action=="move_selected_door"))
                    throw new InvalidOperationException("已有窗修复不能转为新建或移动构件。请选择窗后检查遮挡。");
                if(repairWindow && !inspectedWindow && action.Action=="reply" && referenceContext.SelectionIds.Length==0 && !message.Any(char.IsDigit))
                    action.Text="请选中没切透的窗，或告诉我窗实例 ID。我会先检查宿主和相邻墙。";
                response.Text = string.IsNullOrWhiteSpace(action.Text) ? "已收到建模意图。" : action.Text;
                if (action.Action == "stage")
                {
                    SetRequest(action.Batch, null, RequireChatDocument(referenceContext.Token));
                    ShowChatProposal("批量放置 " + action.Batch.Rows.Count + " 行");
                    response.Text += $"\n已准备 {action.Batch.Rows.Count} 条记录，可以检查后预检。";
                    AddChatLink("打开任务并预检", "work");
                }
                if (action.Action == "search") await ReportSearch(response, action.Query);
                if (action.Action == "reference_tool")
                {
                    if(mode!=SidebarMode.Classic&&action.Reference.Tool=="apply_drawing_plan"&&host is RevitWorkbenchHost localHost){
                        var frozen=formatter.Serialize(action.Reference.Arguments);
                        var plan=await localHost.PlanTask(new SidebarIntent{Kind="drawing"},RequireChatDocument(referenceContext.Token),frozen);
                        response.Text="以下为本次完整计划。确认仅对这份清单有效。";
                        await PresentLocal(plan,mode);
                        return;
                    }
                    SetReference(action.Reference,null,RequireChatDocument(referenceContext.Token));
                    resumeChat = async (value,cancel) =>
                    {
                        session.Complete(value);
                        if(action.Reference.Tool==WindowCut.Cut) cuts.Remove((WindowCut.Id(action.Reference,"windowId"),WindowCut.Id(action.Reference,"wallId")));
                        response = AddMessage("正在核对执行结果…",false);
                        await Continue(cancel);
                    };
                    ShowChatProposal(action.Reference.Tool==WallOpenings.Create ? "独立墙洞，不随窗移动。按墙起点定位，绝对标高 mm，请确认墙号和尺寸。"+ReferenceTools.Describe(action.Reference) : action.Reference.Tool==WindowCut.Cut ? cutSummary : action.Reference.Tool=="replicate_beam_layout" ? layoutSummary : ReferenceTools.Describe(action.Reference));
                    response.Text = "请检查以下操作，确认后执行。";
                    AddChatLink("查看任务明细","work");
                }
                if (action.Action == "native_plan")
                {
                    SetNative(action.Plan, null, RequireChatDocument(referenceContext.Token));
                    ShowChatProposal($"原生建模 {action.Plan.Steps.Count} 步 · " + string.Join("、", action.Plan.Steps.Take(6).Select(step => step.Op))
                        + (action.Plan.Steps.Count > 6 ? "…（完整步骤见任务明细）" : ""));
                    response.Text += $"\n已准备 {action.Plan.Steps.Count} 个 Revit 建模步骤。";
                    AddChatLink("打开建模计划并预检", "work");
                }
                if (action.Action == "move_selected_door") await ReportDoorMove(response, DoorIntent.ParseTarget(action.Target));
            }
            if(repairWindow && referenceContext.SelectionIds.Length==1 && !message.Any(char.IsDigit))
            {
                source.Token.ThrowIfCancellationRequested();
                response.Text="正在检查已选窗的真实切口和相邻墙…";
                var start=new ReferenceCommand{Tool=WindowCut.Preview,Arguments=new Dictionary<string,object>{{"windowId",referenceContext.SelectionIds[0]}}};
                try { context+="\n已完成 inspect_window_cut，无需重复查询。检查数据："+await ReadTool(start); }
                catch(Exception ex) when(ex is ArgumentException || ex is Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    start.Tool=WallOpenings.Estimate;
                    context+="\n实际切口不可得。只读估算如下，继续查同线墙："+await ReadTool(start);
                    inspectedWindow=true;
                }
            }
            await Continue(source.Token);
            recent.Add(message);
            recent.Add(response.Text.Length > 1600 ? response.Text.Substring(0, 1600) : response.Text);
            while (recent.Count > 6) recent.RemoveRange(0, 2);
        }
        catch (OperationCanceledException)
        {
            response.Text = source.IsCancellationRequested ? "已停止。" : "请求超时，请重试。";
            RestoreDraft(input, files);
        }
        catch (Exception ex)
        {
            response.Text = "这条指令未完成：" + ex.Message;
            RestoreDraft(input, files);
        }
        finally { modelRequest = null; }
    });

    private void RestoreDraft(string input, DrawingAttachment[] files)
    {
        if (prompt.Text.Length == 0) prompt.Text = input;
        if (attachments.Count == 0) attachments.AddRange(files);
        FillChips();
    }

    private async Task ReportDoorMove(TextBlock response, LevelHint target)
    {
        response.Text = "正在读取选中的门、项目标高和宿主墙…";
        var plan = await host.PreviewDoor(target);
        response.Text = plan.Summary;
        if (!plan.Ready) return;
        InvalidateChatProposal();
        pendingDoorAction = async () =>
        {
            var result = AddMessage("正在执行并读回门的位置…", false);
            try { result.Text = await host.MoveDoor(plan); }
            catch (Exception error) { result.Text = error.Message; }
        };
        var approve = MakeButton("确认移动这扇门", () => Run(async () =>
        {
            if (pendingDoorAction == null) return;
            var door = pendingDoorAction;
            DiscardDoor();
            await door();
        }), true);
        approve.HorizontalAlignment = HorizontalAlignment.Left;
        approve.Margin = new Thickness(14, 4, 14, 3);
        pendingDoor = approve;
        feed.Children.Add(approve);
        conversationScroll.ScrollToEnd();
    }

    private static string RequireChatDocument(string token) =>
        token ?? throw new InvalidOperationException("发出指令时没有活动项目，请打开项目后重发。");

    private void DiscardDoor()
    {
        if (pendingDoor != null) pendingDoor.IsEnabled = false;
        pendingDoor = null;
        pendingDoorAction = null;
    }

    private Func<string,CancellationToken,Task> resumeChat;
    private void InvalidateChatProposal()
    {
        pendingLocal=null;
        resumeChat = null;
        chatTaskPending = false;
        chatProposalVersion++;
    }

    private void ShowChatProposal(string summary)
    {
        chatTaskPending = true;
        var version = chatProposalVersion;
        AddMessage(summary, false);
        var button = MakeButton("确认执行", () => Run(() => ConfirmChatProposal(version)), true);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(14, 4, 14, 3);
        feed.Children.Add(button);
        conversationScroll.ScrollToEnd();
    }

    private async Task ConfirmChatProposal(int version)
    {
        if (!chatTaskPending || version != chatProposalVersion)
        {
            AddMessage("这条提案已处理、取消或被新提案替换。", false);
            return;
        }
        if(modePicker.SelectedIndex==2){AddMessage("只读模式不能写入。",false);return;}
        if(pendingLocal!=null){
            var plan=pendingLocal;InvalidateChatProposal();await RunLocal(plan);return;
        }
        await PrepareTask();
        if (prepared?.Ready != true && preparedNative?.Ready != true && !preparedReference.HasValue)
        {
            AddMessage("预检未通过，查看任务明细。", false);
            return;
        }
        await ExecuteTask(true);
    }

    private void ChatReceipt(bool fromChat, string token, string text)
    {
        if (!fromChat) return;
        lastExecution = (token, text.Length > 2000 ? text.Substring(0, 2000) + "…" : text);
        AddMessage(text.Length > 520 ? text.Substring(0, 520) + "…" : text, false);
        AddChatLink("查看执行结果", "details");
    }

    private async Task ReportSearch(TextBlock response, string value)
    {
        query.Text = value;
        var count = await Search(value);
        response.Text = count == 0 ? "本地族库没有匹配结果。试试更短的族名。" :
            $"找到 {count} 个族候选。\n" + string.Join("\n", matches.Items.Cast<FamilyHit>().Take(3).Select(hit => "• " + hit.Name));
        if (count > 0) AddChatLink("查看族库候选", "work");
    }

    private void AddChatLink(string text, string destination)
    {
        var link = MakeButton(text, () => Navigate(destination));
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.Margin = new Thickness(14, 4, 14, 3);
        feed.Children.Add(link);
        conversationScroll.ScrollToEnd();
    }

    private async Task<int> Search(string text)
    {
        var found = await Task.Run(() => library().Search(text));
        matches.ItemsSource = found;
        status.Text = $"显示 {found.Count} 个族候选。";
        return found.Count;
    }

    private void ShowTypes() => Run(async () =>
    {
        if (!(matches.SelectedItem is FamilyHit hit)) return;
        var value = await Task.Run(() => library().Types(hit.AssetId));
        var parser = new JavaScriptSerializer();
        var data = parser.Deserialize<Dictionary<string, object>>(parser.Serialize(value));
        var headers = ((System.Collections.IEnumerable)data["headers"]).Cast<object>().ToArray();
        typeGrid.Columns.Clear();
        for (var i = 0; i < headers.Length; i++)
            typeGrid.Columns.Add(new DataGridTextColumn { Header = i == 0 ? "族类型" : headers[i],
                Binding = new Binding("[" + i + "]"), MinWidth = 86 });
        typeGrid.ItemsSource = data["rows"] as System.Collections.IEnumerable;
        typeGrid.Visibility = headers.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        report.Text = headers.Length == 0 ? hit.Name + " 无独立类型目录，尺寸需要在 Revit 中核实。"
            : hit.Name + " · " + hit.RelativePath + ((bool)data["truncated"] ? " · 显示前 60 行" : "");
        Navigate("details");
    });

    private void Import()
    {
        var picker = new OpenFileDialog { Filter = "CSV 文件 (*.csv)|*.csv", CheckFileExists = true };
        if (picker.ShowDialog() != true) return;
        SetRequest(Input.ReadCsv(System.IO.Path.GetFileNameWithoutExtension(picker.FileName), Input.ReadText(picker.FileName)), null);
    }

    private void ImportNative()
    {
        var picker = new OpenFileDialog { Filter = "建模计划 (*.json)|*.json", CheckFileExists = true };
        if (picker.ShowDialog() != true) return;
        var plan = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Deserialize<NativePlan>(Input.ReadText(picker.FileName));
        SetNative(plan, null);
    }

    private void ImportAgent()
    {
        var job = AgentPipe.Take();
        if (job == null) { status.Text = "没有待接收的 Agent 任务。"; return; }
        if (job.Reference != null) SetReference(job.Reference, job);
        else if (job.Plan != null) SetNative(job.Plan, job);
        else SetRequest(job.Request, job);
    }

    private void SetReference(ReferenceCommand request, QueuedJob job, string documentToken = null)
    {
        if (agentJob != null && agentJob != job && (agentJob.State == "received" || agentJob.State == "ready" || agentJob.State == "blocked"))
            AgentPipe.Report(agentJob, "replaced", null);
        DiscardDoor();
        InvalidateChatProposal();
        chatDocumentToken = documentToken;
        agentJob = job;
        referenceCommand = request;
        referenceDocumentToken = job?.DocumentToken ?? documentToken;
        preparedReference = null;
        nativePlan = null;
        preparedNative = null;
        imported = null;
        prepared = null;
        resultPlan = null;
        batchId.Text = request.Tool;
        rows.ItemsSource = new[] { new RowResult { Key = request.Tool, Status = "imported", Message = "等待工具预检" } };
        var args = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(request.Arguments ?? new Dictionary<string, object>());
        status.Text = $"已接收 {request.Tool}。确认前请检查参数。";
        report.Text = args;
        UpdateButtons();
    }

    private async Task CheckReference()
    {
        preparedReference = null;
        try
        {
            var check = await Task.Run(() => host.PreviewReference(referenceCommand));
            preparedReference = await host.BindReference(referenceDocumentToken);
            rows.ItemsSource = new[] { new RowResult { Key = referenceCommand.Tool, Status = "ready", Message = check } };
            AgentPipe.ReportReference(agentJob, "ready", new { tool = referenceCommand.Tool });
            status.Text = "参数符合契约，文档已绑定。可在确认后执行。";
        }
        catch (Exception ex)
        {
            AgentPipe.ReportReference(agentJob, "blocked", new { error = ex.Message });
            throw;
        }
    }

    private async Task ExecuteReference(bool confirmed)
    {
        if (!preparedReference.HasValue) return;
        var approval = preparedReference.Value;
        var command = referenceCommand;
        var args = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(command.Arguments ?? new Dictionary<string, object>());
        var detail = args.Length > 1100 ? args.Substring(0, 1100) + "…（完整参数见结果与明细）" : args;
        if (!confirmed && MessageBox.Show($"在「{approval.Title}」执行 {command.Tool}？\n\n{detail}",
            "确认 Revit 工具", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var fromChat = chatTaskPending && pendingLocal==null;
        var resume = resumeChat;
        InvalidateChatProposal();
        if (fromChat) referenceCommand = null;
        preparedReference = null;
        AgentPipe.ReportReference(agentJob, "executing", null);
        try
        {
            var result = await host.CallReference(command, approval.Token, true);
            AgentPipe.ReportReference(agentJob, "completed", result);
            report.Text = new JavaScriptSerializer { MaxJsonLength = 1048576 }.Serialize(result);
            rows.ItemsSource = new[] { new RowResult { Key = command.Tool, Status = "completed", Message = "工具已返回结果" } };
            status.Text = "参考工具已返回结果。";
            var headline = result is Dictionary<string, object> receipt && receipt.TryGetValue("resultUnavailable", out var unavailable) && unavailable is true
                ? "工具回执不完整，请读回核对后再重试。" : "Revit 工具回执 · " + command.Tool;
            ChatReceipt(fromChat, approval.Token, headline + "\n" + report.Text);
            if (!fromChat) Navigate("details");
            else if (resume != null && !(result is Dictionary<string,object> map && map.ContainsKey("resultUnavailable")))
            {
                using var cancel = new CancellationTokenSource();
                modelRequest=cancel;
                UpdateButtons();
                try { await resume(report.Text,cancel.Token); }
                catch(Exception error) { AddMessage("上一步工具已返回，后续规划已停止，请核对回执，勿重复执行。"+error.Message,false); }
                finally { modelRequest=null; }
            }
        }
        catch (Exception ex)
        {
            AgentPipe.ReportReference(agentJob, "failed", new { error = ex.Message });
            report.Text=ex.Message;
            status.Text="执行未完成";
            rows.ItemsSource=new[]{new RowResult{Key=command.Tool,Status="failed",Message=ex.Message}};
            ChatReceipt(fromChat, approval.Token, "执行未完成：" + ex.Message);
            if (!fromChat) throw;
        }
    }

    private void SetNative(NativePlan plan, QueuedJob job, string documentToken = null)
    {
        if (agentJob != null && agentJob != job &&
            (agentJob.State == "received" || agentJob.State == "ready" || agentJob.State == "blocked"))
            AgentPipe.Report(agentJob, "replaced", null);
        DiscardDoor();
        InvalidateChatProposal();
        chatDocumentToken = documentToken;
        agentJob = job;
        referenceCommand = null;
        preparedReference = null;
        nativePlan = NativeContract.Validate(plan);
        imported = null;
        prepared = null;
        preparedNative = null;
        resultPlan = null;
        batchId.Text = nativePlan.PlanId;
        rows.ItemsSource = nativePlan.Steps.Select(step => new RowResult { Key = step.Key, Status = "imported",
            Message = step.Op + (string.IsNullOrWhiteSpace(step.Name) ? "" : " · " + step.Name) }).ToList();
        status.Text = report.Text = $"已接收 {nativePlan.Steps.Count} 个建模步骤，请先预检。";
        UpdateButtons();
    }

    private async Task PreviewNative()
    {
        preparedNative = null;
        try { preparedNative = await host.InspectNative(nativePlan, agentJob?.DocumentToken ?? chatDocumentToken); }
        catch (Exception ex)
        {
            AgentPipe.Report(agentJob, "blocked", new List<RowResult> { new RowResult { Status = "blocked", Message = ex.Message } });
            throw;
        }
        rows.ItemsSource = preparedNative.Rows;
        AgentPipe.Report(agentJob, preparedNative.Ready ? "ready" : "blocked", preparedNative.Rows);
        status.Text = report.Text = preparedNative.Ready ? $"建模计划已预检 {preparedNative.Rows.Count} 步，可提交整个事务。" :
            "建模计划有阻塞，查看逐步说明。";
        if (!preparedNative.Ready) Navigate("details");
    }

    private async Task ExecuteNative(bool confirmed)
    {
        var approved = preparedNative;
        if (approved?.Ready != true || !confirmed && MessageBox.Show(
            $"确认在「{approved.Title}」执行 {approved.Rows.Count} 个建模步骤？",
            "确认建模计划", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var fromChat = chatTaskPending;
        InvalidateChatProposal();
        if (fromChat) nativePlan = null;
        preparedNative = null;
        AgentPipe.Report(agentJob, "executing", null);
        BatchResult outcome;
        try { outcome = await host.ApplyNative(approved); }
        catch (Exception ex)
        {
            AgentPipe.Report(agentJob, "not_committed", new List<RowResult> { new RowResult { Status = "blocked", Message = ex.Message } });
            throw;
        }
        AgentPipe.Report(agentJob, outcome.Committed ? "committed" : "not_committed", outcome.Rows, outcome.Warnings);
        rows.ItemsSource = outcome.Rows;
        resultPlan = new Plan { Document = approved.Document };
        var completed = outcome.Rows.Count(row => row.Status == "created" || row.Status == "existing" || row.Status == "updated");
        status.Text = (outcome.Committed ? "事务已提交" : "事务未提交") + $" · 已读回 {completed} 个步骤";
        report.Text = status.Text + Environment.NewLine + string.Join(Environment.NewLine, outcome.Warnings.Distinct());
        ChatReceipt(fromChat, chatDocumentToken, report.Text);
        if (!fromChat) Navigate("details");
    }

    private void SetRequest(BatchRequest request, QueuedJob job, string documentToken = null)
    {
        if (agentJob != null && agentJob != job &&
            (agentJob.State == "received" || agentJob.State == "ready" || agentJob.State == "blocked"))
            AgentPipe.Report(agentJob, "replaced", null);
        DiscardDoor();
        InvalidateChatProposal();
        chatDocumentToken = documentToken;
        agentJob = job;
        referenceCommand = null;
        preparedReference = null;
        nativePlan = null;
        preparedNative = null;
        imported = request.Rows;
        resultPlan = null;
        prepared = null;
        batchId.Text = request.BatchId;
        rows.ItemsSource = request.Rows.Select(row => new RowResult { Key = row.Key, Status = "imported",
            Message = $"{row.Level} · {row.Family} · {row.Type} · ({row.X}, {row.Y}) mm" }).ToList();
        report.Text = status.Text = $"已导入 {imported.Count} 行。点击预检检查当前项目。";
        UpdateButtons();
    }

    private void Preview() => Run(PrepareTask);

    private async Task PrepareTask()
    {
        if (referenceCommand != null) { await CheckReference(); return; }
        if (nativePlan != null) { await PreviewNative(); return; }
        prepared = null;
        var request = Input.Validate(new BatchRequest { BatchId = batchId.Text, Rows = imported });
        var index = library();
        var hits = await Task.Run(() => index.Find(request.Rows.Select(row => row.AssetId)));
        try { prepared = await host.Prepare(request, index, hits, agentJob?.DocumentToken ?? chatDocumentToken); }
        catch (BridgeCallException ex) when (ex.Code == "document_changed" || ex.Code == "no_document")
        {
            if (agentJob != null) AgentPipe.Report(agentJob, "blocked", new List<RowResult> { new RowResult { Status = "blocked", Message = ex.Message } });
            throw;
        }
        var result = prepared.Rows.Select(row => row.Result).ToList();
        rows.ItemsSource = result;
        resultPlan = prepared;
        AgentPipe.Report(agentJob, prepared.Ready ? "ready" : "blocked", result);
        report.Text = status.Text = prepared.Ready
            ? $"预检完成：{result.Count} 行，待载入的族将在事务中验证。"
            : $"有 {result.Count(row => row.Status == "blocked")} 行阻塞，请查看结果明细。";
        if (!prepared.Ready) Navigate("details");
    }

    private void Execute() => Run(() => ExecuteTask(false));

    private async Task ExecuteTask(bool confirmed)
    {
        if(modePicker.SelectedIndex==2&&agentJob==null)throw new InvalidOperationException("侧栏处于只读模式。");
        if (referenceCommand != null) { await ExecuteReference(confirmed); return; }
        if (nativePlan != null) { await ExecuteNative(confirmed); return; }
        var last = prepared;
        if (last?.Ready != true || !confirmed && MessageBox.Show($"确认在项目「{last.DocumentTitle}」执行 {last.Rows.Count} 行？",
            "确认批量放置", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var fromChat = chatTaskPending;
        InvalidateChatProposal();
        if (fromChat) imported = null;
        prepared = null;
        var request = new BatchRequest { BatchId = last.BatchId, Rows = last.Rows.Select(row => row.Input).ToList() };
        var index = library();
        var hits = await Task.Run(() => index.Find(request.Rows.Select(row => row.AssetId)));
        AgentPipe.Report(agentJob, "executing", null);
        BatchResult outcome;
        try { outcome = await host.Apply(last, request, index, hits); }
        catch (Exception ex)
        {
            AgentPipe.Report(agentJob, "not_committed", new List<RowResult> { new RowResult { Status = "blocked", Message = ex.Message } });
            throw;
        }
        AgentPipe.Report(agentJob, outcome.Committed ? "committed" : "not_committed", outcome.Rows, outcome.Warnings);
        rows.ItemsSource = outcome.Rows;
        resultPlan = last;
        status.Text = $"{(outcome.Committed ? "提交成功" : "未提交")} · 新建 {outcome.Rows.Count(r => r.Status == "created")} · 已有 {outcome.Rows.Count(r => r.Status == "existing")}";
        report.Text = status.Text + Environment.NewLine + string.Join(Environment.NewLine, outcome.Warnings.Distinct());
        ChatReceipt(fromChat, chatDocumentToken, report.Text);
        if (!fromChat) Navigate("details");
    }

    private void Locate() => Run(async () =>
    {
        if (!(rows.SelectedItem is RowResult row) || row.ElementId <= 0)
            throw new InvalidOperationException("请选中已创建或已存在的构件。");
        await host.Locate(resultPlan, row.ElementId);
    });

    private async void Run(Func<Task> run)
    {
        if (busy || disposed) return;
        busy = true;
        UpdateButtons();
        try { await run(); }
        catch (Exception ex) { if (!disposed) ShowError(ex); }
        finally { busy = false; if (!disposed) UpdateButtons(); }
    }

    private void ShowError(Exception error)
    {
        if (current == "api") apiResult.Text = error.Message;
        else if (current == "chat") AddMessage(error.Message, false);
        else status.Text = report.Text = error.Message;
    }

    private void UpdateButtons()
    {
        modePicker.IsEnabled=!busy;
        preview.IsEnabled = !busy && (imported != null || nativePlan != null || referenceCommand != null);
        apply.IsEnabled = !busy && (prepared?.Ready == true || preparedNative?.Ready == true || preparedReference.HasValue);
        batchId.IsEnabled = !busy && nativePlan == null && referenceCommand == null && string.IsNullOrEmpty(agentJob?.DocumentToken ?? chatDocumentToken);
        cancel.Visibility = modelRequest == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button MakeButton(string text, Action action, bool primary = false, bool bypassBusy = false)
    {
        var button = new Button
        {
            Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 2, 5, 2),
            MinHeight = 32, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand,
            Background = primary ? ColorBrush("#087974") : ColorBrush("#FFFFFF"),
            Foreground = primary ? Brushes.White : ColorBrush("#36435F"),
            BorderBrush = primary ? ColorBrush("#087974") : ColorBrush("#D8DCEB"), BorderThickness = new Thickness(1)
        };
        var shell = new FrameworkElementFactory(typeof(Border));
        shell.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        shell.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        shell.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetBinding(HorizontalAlignmentProperty, new Binding("HorizontalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        shell.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = shell };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(OpacityProperty, .83));
        template.Triggers.Add(hover);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(OpacityProperty, .38));
        template.Triggers.Add(disabled);
        button.Template = template;
        button.Click += (_, __) =>
        {
            if ((!busy || bypassBusy) && !disposed)
                try { action(); } catch (Exception error) { ShowError(error); }
        };
        return button;
    }

    private Button Button(Panel container, string text, Action action, bool primary = false, bool bypassBusy = false)
    {
        var button = MakeButton(text, action, primary, bypassBusy);
        container.Children.Add(button);
        return button;
    }
    private static StackPanel Card(StackPanel page, string title)
    {
        var body = new StackPanel();
        var card = new Border { Child = body, Background = Brushes.White, CornerRadius = new CornerRadius(6),
            BorderBrush = ColorBrush("#D7E0EA"), BorderThickness = new Thickness(1), Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8) };
        body.Children.Add(Title(title, 15));
        page.Children.Add(card);
        return body;
    }

    private static WrapPanel Bar(Panel parent) { var bar = new WrapPanel(); parent.Children.Add(bar); return bar; }
    private static StackPanel Page() => new StackPanel { Margin = new Thickness(8) };
    private static ScrollViewer Scroll(UIElement element) => new ScrollViewer { Content = element, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private static TextBlock Copy(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 5) };
    private static TextBlock Title(string text, double size) { var title = Copy(text); title.FontSize = size; title.FontWeight = FontWeights.SemiBold; return title; }
    private static Brush ColorBrush(string value) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));

    public void Dispose()
    {
        disposed = true;
        modelRequest?.Cancel();
        host?.Dispose();
    }

}
