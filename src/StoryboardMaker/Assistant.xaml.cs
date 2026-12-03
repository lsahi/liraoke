using System.IO;
using System.Text.Json;
using System.Windows;
using KaraokeFilmMaker.Application.Ai;
using KaraokeFilmMaker.Application.Preferences;
using KaraokeFilmMaker.Infrastructure.Ai;
using KaraokeFilmMaker.Infrastructure.Persistence;
using KaraokeFilmMaker.Infrastructure.Storyboard;
using Microsoft.Win32;

namespace StoryboardMaker;

public partial class Assistant : Window
{
    private UserPreferenceStore? store;
    private readonly PiCordisChatService service;
    private readonly List<AiChatMessage> history = [];
    private CancellationTokenSource? running;
    private static string Pointer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StoryboardMaker","ai-config-path.txt");
    internal Assistant(IAiToolExecutor tools)
    {
        InitializeComponent();
        service = new(toolFactory: () => tools);
        try
        {
            string pointer = File.Exists(Pointer) ? Pointer : Path.Combine(AppContext.BaseDirectory,"ai-config-path.txt");
            if (File.Exists(Path.Combine(AppContext.BaseDirectory,"user-preferences.json")) && new UserPreferenceStore(AppContext.BaseDirectory).Load().AiProviders.Count > 0) LoadConfig(Path.Combine(AppContext.BaseDirectory,"user-preferences.json"));
            else if (File.Exists(pointer)) LoadConfig(File.ReadAllText(pointer).Trim());
            else Status.Text = "请选择 LiraOK 安装目录中的 user-preferences.json。";
        }
        catch (Exception e) { Status.Text = e.Message; }
        Closed += (_,_) => running?.Cancel();
    }
    private void LoadConfig(string path)
    {
        var source = new UserPreferenceStore(Path.GetDirectoryName(path)!);
        var providers = source.Load().AiProviders;
        if (providers.Count == 0) throw new InvalidDataException("配置中没有 AI 供应商。");
        store = source;
        Models.ItemsSource = providers;
        Models.SelectedIndex = 0;
        Status.Text = "已关联 LiraOK 的 AI 配置";
    }
    private void Choose(object sender,RoutedEventArgs e)
    {
        if (running != null) return;
        var dialog = new OpenFileDialog {Filter="LiraOK 配置|user-preferences.json"};
        if(dialog.ShowDialog(this)!=true)return;
        try { LoadConfig(dialog.FileName); Directory.CreateDirectory(Path.GetDirectoryName(Pointer)!); File.WriteAllText(Pointer,dialog.FileName); }
        catch(Exception ex){Status.Text=ex.Message;}
    }
    private async void Send(object sender,RoutedEventArgs e)
    {
        if(running!=null){running.Cancel();return;}
        if(Models.SelectedItem is not AiProviderPreference provider || store==null)return;
        string text=Prompt.Text.Trim();
        if(text.Length==0)return;
        using var cancel=new CancellationTokenSource();
        try
        {
            if(store.ContainsCredential(text)){Status.Text="请在配置页管理密钥。";return;}
            var credentials=UserPreferenceStore.ReadAiCredentials(provider);
            running=cancel; Models.IsEnabled=false; SendButton.Content="停止"; Prompt.Clear();
            Chat.AppendText($"\n你 · {text}\n\n助手 · ");
            string answer="";
            await foreach(var ev in service.StreamAsync(provider,credentials,AiContextWindow.Select(history),
                "当前客户端为独立 Storyboard Maker，使用本轮场景工具。保存由用户选择位置。\n"+text,cancel.Token))
            {
                if(ev.Type=="text"){answer+=ev.Text;Chat.AppendText(ev.Text);Chat.ScrollToEnd();}
                if(ev.Type=="error")throw new InvalidOperationException(ev.Text);
                Status.Text=ev.Type=="tool_started"?"正在调用场景工具…":ev.Type=="done"?"完成":"正在处理…";
            }
            history.Add(new("user",text)); history.Add(new("assistant",answer));
        }
        catch(OperationCanceledException){Status.Text="已停止";}
        catch(Exception ex){Status.Text=ex.Message;}
        finally{running=null;Models.IsEnabled=true;SendButton.Content="发送";}
    }
}

public partial class Editor : IAiToolExecutor
{
    private void OpenAssistant(object sender,RoutedEventArgs e)
    {
        Stop();
        new Assistant(this){Owner=this}.ShowDialog();
    }

    JsonElement IAiToolExecutor.Definitions => JsonSerializer.SerializeToElement(new[]{
        Tool("scene","查询场景及当前时间、对象 ID，offset 分页",("offset","integer")),
        Tool("inspect","读取指定实例及其原生脚本",("id","string")),
        Tool("seek","定位播放头，秒",("seconds","number")),
        Tool("select","定位并选中对象",("id","string")),
        Tool("edit","批准后修改一个实例，仅提供需要变更的字段。坐标为1280x720，size为百分比",("id","string"),("name","string"),("x","number"),("y","number"),("start","number"),("end","number"),("size","number")),
        Tool("text","批准后新建文字对象",("name","string"),("start","number"),("end","number")),
        Tool("layer","实例前移、后移或删除，action 为 forward/backward/delete",("id","string"),("action","string")),
        Tool("script","预览并由用户批准替换指定 osu 实例。source 为完整单精灵 [Events] 脚本，时间为场景绝对毫秒",("id","string"),("source","string")),
        Tool("js_preview","以指定精灵的素材目录生成 JS 动画预览，用户手动运行、决定替换或新增。source 必须 export default function({sprite})，可用 move、scale、fade。",("id","string"),("source","string")),
        Tool("save","打开场景另存窗口"),
        Tool("import_project","用户选择 .lrn 或 .osz")
    });
    private static object Tool(string name,string description,params (string name,string type)[] fields) =>
        new {name,description,parameters=new {type="object",properties=fields.ToDictionary(f=>f.name,f=>new{type=f.type}),additionalProperties=false}};
    async Task<object> IAiToolExecutor.ExecuteAsync(string name,JsonElement a,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var owner=OwnedWindows.OfType<Assistant>().FirstOrDefault();
        bool Confirm(string message)=> MessageBox.Show(owner??(Window)this,message,"批准 AI 操作",MessageBoxButton.YesNo)==MessageBoxResult.Yes;
        string Str(string key)=>a.GetProperty(key).GetString()!;
        double Num(string key,double fallback) => a.TryGetProperty(key,out var v)?v.GetDouble():fallback;
        Item Target()=>items.FirstOrDefault(i=>i.Id.ToString()==Str("id"))??throw new InvalidOperationException("实例不存在，请刷新场景。");
        switch(name)
        {
            case "scene": return new {time=Seek.Value,selected=Current?.Id,count=items.Count,objects=items.Skip(Math.Max(0,(int)Num("offset",0))).Take(40).Select(i=>new{i.Id,i.Name,i.Kind,i.Start,i.End}).ToArray()};
            case "inspect": {var i=Target();return new{i.Id,i.Name,i.Kind,i.X,i.Y,i.Size,i.Start,i.End,i.Script};}
            case "seek": Seek.Value=Num("seconds",Seek.Value);return new{time=Seek.Value};
            case "select": {var i=Target();Layers.SelectedItem=i; Seek.Value=i.Start; return new{selected=i.Id};}
            case "save": return new{saved=SaveFile()};
            case "import_project": {var path=Pick("工程|*.lrn;*.osz");if(path==null)return "已取消";await ImportAsync(path);return new{scene=Title,count=items.Count};}
            case "layer": {var i=Target();string action=Str("action");if(action is not ("forward" or "backward" or "delete"))throw new ArgumentException("无效操作");
                if(!Confirm($"{action} · {i.Name} · {i.TimeLabel}"))return "用户取消";
                Layers.SelectedItem=i;if(action=="delete")Remove(this,new());else Reorder(action=="forward"?-1:1);return "已执行";}
            case "edit": case "text": {
                var i=name=="edit"?Target():new Item("歌词","text");
                var next=i with{Name=a.TryGetProperty("name",out var n)?n.GetString()!:i.Name,X=Num("x",i.X),Y=Num("y",i.Y),Start=Num("start",i.Start),End=Num("end",i.End),Size=Num("size",i.Size)};
                if(string.IsNullOrWhiteSpace(next.Name)||!double.IsFinite(next.X+next.Y+next.Start+next.End+next.Size)||next.Start<0||next.End<=next.Start||next.Size<=0||next.Size>2000)throw new ArgumentException("参数无效");
                if(!Confirm($"{name} · {i.Name}\n{a}"))return "用户取消";
                if(name=="edit")Replace(i,next);else Insert(next);return new{applied=next.Id};}
            case "js_preview": case "script": {var i=Target();if(i.Kind!="osu"||i.File==null)throw new ArgumentException("请选择 osu 精灵");
                bool js=name=="js_preview";
                var dialog=new ScriptWindow(js,i.File,Str("source"),js){Owner=owner??(Window)this};
                if(dialog.ShowDialog()!=true)return "用户取消";
                ApplyGenerated(dialog.Script,i.File,dialog.AppendInstances?null:i);return new{applied=true,added=dialog.AppendInstances};}
            default: throw new ArgumentException("未知工具");
        }
    }
}
