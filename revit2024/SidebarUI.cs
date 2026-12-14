using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;
namespace BimBatch2024;
internal sealed partial class Workbench
{
    private readonly ComboBox modePicker=new ComboBox{
        ItemsSource=new[]{"任务确认","下次自动","只读","经典模式"},SelectedIndex=0,
        ToolTip="仅作用于侧栏。本地隔离、恢复及最多 200 根直梁复制支持单次自动。其他写入仍需确认。只读模式仅运行本地查询。",
        Width=98,MinHeight=28,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(2,4,2,4)
    };
    private SidebarPlan pendingLocal;
    private async Task RunLocal(SidebarPlan plan){
        using var stop=new CancellationTokenSource();
        modelRequest=stop;UpdateButtons();
        try{
            var text=await ((RevitWorkbenchHost)host).RunTask(plan,stop.Token);
            AddMessage(text,false);
            lastExecution=(plan.Token,text);
        }finally{modelRequest=null;UpdateButtons();}
    }
    private async Task PresentLocal(SidebarPlan plan,SidebarMode mode){
        if(plan.Intent.Kind=="join"&&(plan.Count==0||plan.Count>150)||plan.Intent.ReadOnly||plan.Intent.Kind=="cut"&&plan.Count==0||mode==SidebarMode.ReadOnly){
            AddMessage(plan.Summary+"\n未写入模型。",false);return;
        }
        if(mode==SidebarMode.AutoOnce&&plan.CanAuto){
            AddMessage(plan.Summary,false);await RunLocal(plan);return;
        }
        InvalidateChatProposal();
        pendingLocal=plan;
        ShowChatProposal(plan.Summary);
    }
    private async Task<bool> LocalInput(string input,SidebarMode mode){
        if(mode==SidebarMode.Classic||!(host is RevitWorkbenchHost localHost))return false;
        var intent=attachments.Count==0?SidebarIntent.Parse(input):null;
        if(intent==null){
            if(mode!=SidebarMode.ReadOnly)return false;
            if(attachments.Count==0&&Input.RouteSearch(input)!=input)return false;
            AddMessage("只读模式支持查族、检查选中窗、检查梁板衔接及预览本地任务。切换到任务确认可使用模型规划。",false);return true;
        }
        DiscardDoor();prompt.Clear();AddMessage(input,true);
        var plan=await localHost.PlanTask(intent);
        await PresentLocal(plan,mode);
        return true;
    }
}