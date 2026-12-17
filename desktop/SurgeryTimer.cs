using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Security.Cryptography;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace SurgeryTimer {
 public sealed class CaseRecord {
  public string Id {get;set;} public int Number {get;set;}
  public bool TurnoverStarted {get;set;}
  public long Start {get;set;} public long? End {get;set;} public long? TurnoverEnd {get;set;}
 }
 public sealed class SessionRecord {
  public string AnesthetistName {get;set;} public string Id {get;set;} public string Date {get;set;} public long? End {get;set;}
  public List<CaseRecord> Cases {get;set;}
 }
 public sealed class TimerState {
  public int Version {get;set;} public string Phase {get;set;}
  public string DisplaySize {get;set;}
  public bool ShowTurnoverTimer {get;set;}
  public Dictionary<string,string> Acknowledged {get;set;}
  public List<SessionRecord> Sessions {get;set;}
  public TimerState() {Version=1; Phase="idle"; DisplaySize="large"; ShowTurnoverTimer=true; Acknowledged=new Dictionary<string,string>(); Sessions=new List<SessionRecord>();}
  [ScriptIgnore] public SessionRecord CurrentSession {get {return Sessions.Count==0 || Sessions[Sessions.Count-1].End.HasValue ? null : Sessions[Sessions.Count-1];}}
  [ScriptIgnore] public CaseRecord CurrentCase {get {var s=CurrentSession; return s==null || s.Cases.Count==0 ? null : s.Cases[s.Cases.Count-1];}}
  public bool Apply(int action,long now) {return Apply(action,now,"Test anesthetist");}
  public bool Apply(int action,long now,string anesthetistName) {
   now-=now%TimeSpan.TicksPerMillisecond;
   if(action==1) {
    if(Phase=="surgery")return false;
    var s=CurrentSession;
    if(s==null) {s=new SessionRecord {AnesthetistName=anesthetistName,Id=Guid.NewGuid().ToString(),Date=new DateTime(now,DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd"),Cases=new List<CaseRecord>()};Sessions.Add(s);}
    if(Phase=="turnover")CurrentCase.TurnoverEnd=Math.Max(now,CurrentCase.End.Value);
    s.Cases.Add(new CaseRecord {Id=Guid.NewGuid().ToString(),Number=s.Cases.Count+1,Start=now}); Phase="surgery";return true;
   }
   if(action==2 && Phase=="surgery") {CurrentCase.End=Math.Max(now,CurrentCase.Start);CurrentCase.TurnoverStarted=true;Phase="turnover";return true;}
   if(action==3 && CurrentSession!=null) {
    var c=CurrentCase;
    if(Phase=="surgery")c.End=Math.Max(now,c.Start);
    if(Phase=="turnover")c.TurnoverEnd=Math.Max(now,c.End.Value);
    CurrentSession.End=Math.Max(now,c.End.Value);Phase="idle";return true;
   }
   return false;
  }
  public long SurgerySeconds(long now) {var c=CurrentCase;return c==null?0:Seconds(c.Start,c.End??now);}
  public long TurnoverSeconds(long now) {var c=CurrentCase;return c==null || !c.End.HasValue?0:Seconds(c.End.Value,c.TurnoverEnd??now);}
  public long? LastTurnoverSeconds() {var s=CurrentSession;if(s==null || s.Cases.Count<2)return null;var previous=s.Cases[s.Cases.Count-2];return previous.End.HasValue && previous.TurnoverEnd.HasValue?Seconds(previous.End.Value,previous.TurnoverEnd.Value):(long?)null;}
  public long DisplayedTurnoverSeconds(long now,out bool previous) {previous=false;if(Phase=="surgery"){var last=LastTurnoverSeconds();if(last.HasValue){previous=true;return last.Value;}}return TurnoverSeconds(now);}
  public static long Seconds(long a,long b) {return Math.Max(0,(b-a)/TimeSpan.TicksPerSecond);}
 }
 public sealed class Store {
  public readonly string PathName; public string Warning;
  static JavaScriptSerializer Serializer() {return new JavaScriptSerializer {MaxJsonLength=int.MaxValue};}
  public Store(string directory) {Directory.CreateDirectory(directory);PathName=Path.Combine(directory,"timer-state.json");}
  public static TimerState Copy(TimerState s) {return Serializer().Deserialize<TimerState>(Serializer().Serialize(s));}
  static TimerState Read(string path) {
   var s=Serializer().Deserialize<TimerState>(File.ReadAllText(path));
   if(s==null || s.Version!=1 || s.Sessions==null || (s.Phase!="idle" && s.Phase!="surgery" && s.Phase!="turnover"))throw new InvalidDataException("Invalid state format.");
   for(int i=0;i<s.Sessions.Count;i++) {var session=s.Sessions[i];if(session==null || String.IsNullOrEmpty(session.Id) || session.Cases==null || session.Cases.Count==0 || (i<s.Sessions.Count-1 && !session.End.HasValue))throw new InvalidDataException("Invalid session.");foreach(var c in session.Cases)if(c==null || c.Start<=0 || (c.End.HasValue && c.End<c.Start) || (c.TurnoverEnd.HasValue && (!c.End.HasValue || c.TurnoverEnd<c.End)))throw new InvalidDataException("Invalid case.");}
   if((s.Phase=="idle" && s.CurrentSession!=null) || (s.Phase!="idle" && s.CurrentCase==null) || (s.Phase=="surgery" && s.CurrentCase.End.HasValue) || (s.Phase=="turnover" && (!s.CurrentCase.End.HasValue || s.CurrentCase.TurnoverEnd.HasValue)))throw new InvalidDataException("Invalid active phase.");
   if(s.Acknowledged==null)s.Acknowledged=new Dictionary<string,string>();if(s.DisplaySize!="small" && s.DisplaySize!="large" && s.DisplaySize!="xlarge")s.DisplaySize="large";return s;
  }
  public TimerState Load() {
   if(!File.Exists(PathName) && !File.Exists(PathName+".bak"))return new TimerState();
   try {return Read(PathName);} catch(Exception primary) {
    TimerState recovered;
    try {recovered=Read(PathName+".bak");}catch {throw new InvalidDataException("Timer data could not be read. Existing files were preserved at "+Path.GetDirectoryName(PathName)+". Restore a valid backup before restarting.",primary);}
    if(File.Exists(PathName))File.Move(PathName,PathName+".corrupt-"+Guid.NewGuid().ToString("N"));
    Warning="Recovered the previous saved state from backup. The most recent action may need checking. The damaged file was preserved.";Save(recovered);return recovered;
   }
  }
  public void Save(TimerState state) {
   string temp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
   try {
    byte[] bytes=new UTF8Encoding(false).GetBytes(Serializer().Serialize(state));
    using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {stream.Write(bytes,0,bytes.Length);stream.Flush(true);}
    if(File.Exists(PathName))File.Replace(temp,PathName,PathName+".bak");else File.Move(temp,PathName);
   }finally {if(File.Exists(temp))File.Delete(temp);}
  }
  public static string Stamp(long? tick) {return tick.HasValue?new DateTime(tick.Value,DateTimeKind.Utc).ToString("o",CultureInfo.InvariantCulture):"";}
  public static string Csv(TimerState state) {
   var b=new StringBuilder("SessionId,SessionDate,SessionEndUtc,CaseId,CaseNumber,SurgeryStartUtc,SurgeryEndUtc,SurgerySeconds,TurnoverEndUtc,TurnoverSeconds\r\n");
   foreach(var s in state.Sessions)foreach(var c in s.Cases)b.AppendFormat(CultureInfo.InvariantCulture,"{0},{1},{2},{3},{4},{5},{6},{7},{8},{9}\r\n",s.Id,s.Date,Stamp(s.End),c.Id,c.Number,Stamp(c.Start),Stamp(c.End),c.End.HasValue?TimerState.Seconds(c.Start,c.End.Value).ToString(CultureInfo.InvariantCulture):"",Stamp(c.TurnoverEnd),c.TurnoverEnd.HasValue?TimerState.Seconds(c.End.Value,c.TurnoverEnd.Value).ToString(CultureInfo.InvariantCulture):"");
   return b.ToString();
  }
 }
 public sealed class TimerWindow : Form {
  static Size DisplayDimensions(string size) {return size=="small"?new Size(120,80):size=="xlarge"?new Size(630,420):new Size(420,280);}
  [DllImport("user32.dll",SetLastError=true)]static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
  [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);
  [DllImport("user32.dll")]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
  readonly Store store; TimerState state; readonly NotifyIcon tray; readonly System.Windows.Forms.Timer clock;
  NameDialog activePicker;
  readonly Icon windowIcon; readonly Icon trayIcon;
  static Icon LoadIcon(Size size) {
   using(var stream=typeof(TimerWindow).Assembly.GetManifestResourceStream("ORTimer.ico")) {
    if(stream==null)throw new InvalidDataException("The timer icon is missing. Rebuild OR Timer.");
    using(var icon=new Icon(stream,size))return (Icon)icon.Clone();
   }
  }
  readonly List<int> registered=new List<int>(); readonly ContextMenuStrip menu=new ContextMenuStrip();
  readonly ToolStripMenuItem smallSize=new ToolStripMenuItem("Small (120 × 80)"); readonly ToolStripMenuItem largeSize=new ToolStripMenuItem("Large (420 × 280)"); readonly ToolStripMenuItem extraLargeSize=new ToolStripMenuItem("Extra large (630 × 420)");
  readonly ToolStripMenuItem showTurnover=new ToolStripMenuItem("Show turnover timer");
  readonly bool smoke; readonly BackgroundWorker syncWorker=new BackgroundWorker(); readonly ToolStripMenuItem syncStatus=new ToolStripMenuItem("Sync: waiting"); DateTime nextSync=DateTime.MinValue; bool prompting; bool syncAgain; Point dragOrigin; bool dragging; Font labelFont=new Font("Segoe UI",9f,FontStyle.Regular,GraphicsUnit.Pixel); Font timeFont=new Font("Consolas",20f,FontStyle.Bold,GraphicsUnit.Pixel);
  public TimerWindow(Store data,bool smokeTest) {
   store=data;state=store.Load();smoke=smokeTest;
   AutoScaleMode=AutoScaleMode.None; FormBorderStyle=FormBorderStyle.None; MinimumSize=DisplayDimensions("small");MaximumSize=DisplayDimensions("xlarge");ClientSize=DisplayDimensions(state.DisplaySize);TopMost=true;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;BackColor=Color.FromArgb(17,18,17);DoubleBuffered=true;Text="OR Timer";
   windowIcon=LoadIcon(new Size(32,32));trayIcon=LoadIcon(SystemInformation.SmallIconSize);Icon=windowIcon;
   Location=new Point(Screen.PrimaryScreen.WorkingArea.Right-Width-20,Screen.PrimaryScreen.WorkingArea.Top+20);
   menu.Items.Add("Start surgery   Ctrl+Alt+1",null,delegate{Act(1);});menu.Items.Add("End surgery   Ctrl+Alt+2",null,delegate{Act(2);});menu.Items.Add("End day   Ctrl+Alt+3",null,delegate{Act(3);});menu.Items.Add(new ToolStripSeparator());menu.Items.Add("Show timer",null,delegate{Show();Clamp();TopMost=true;});menu.Items.Add("Export history (CSV)...",null,delegate{Export();});menu.Items.Add("Open data folder",null,delegate{System.Diagnostics.Process.Start(Path.GetDirectoryName(store.PathName));});menu.Items.Add(new ToolStripSeparator());syncStatus.Enabled=false;menu.Items.Add(syncStatus);menu.Items.Add("Website sync details",null,delegate{MessageBox.Show(this,syncStatus.ToolTipText.Length==0?syncStatus.Text:syncStatus.ToolTipText,"Website history sync");});menu.Items.Add("Retry website sync now",null,delegate{BeginSync();});menu.Items.Add("Open website history",null,delegate{System.Diagnostics.Process.Start(SyncEngine.BaseUrl+"/history");});menu.Items.Add(new ToolStripSeparator());menu.Items.Add("Quit (keep timer running)",null,delegate{Close();});ContextMenuStrip=menu;
   smallSize.Click+=delegate{SetDisplaySize("small");};largeSize.Click+=delegate{SetDisplaySize("large");};extraLargeSize.Click+=delegate{SetDisplaySize("xlarge");};
   var sizes=new ToolStripMenuItem("Size");sizes.DropDownItems.Add(smallSize);sizes.DropDownItems.Add(largeSize);sizes.DropDownItems.Add(extraLargeSize);menu.Items.Insert(menu.Items.Count-1,sizes);ApplyDisplaySize();
   showTurnover.Checked=state.ShowTurnoverTimer;showTurnover.Click+=delegate{SetTurnoverVisibility(!state.ShowTurnoverTimer);};menu.Items.Insert(menu.Items.Count-1,showTurnover);
   tray=new NotifyIcon {Icon=trayIcon,Text="OR Timer - right-click for controls",ContextMenuStrip=menu,Visible=true};tray.DoubleClick+=delegate{Show();Clamp();};
   clock=new System.Windows.Forms.Timer {Interval=250};clock.Tick+=delegate {Invalidate();if(!smoke && DateTime.UtcNow>=nextSync)BeginSync();};clock.Start();
   MouseDown+=delegate(object sender,MouseEventArgs e){if(e.Button==MouseButtons.Left){dragging=true;dragOrigin=e.Location;Capture=true;}};
   MouseMove+=delegate(object sender,MouseEventArgs e){if(dragging){Location=new Point(Location.X+e.X-dragOrigin.X,Location.Y+e.Y-dragOrigin.Y);Clamp();}};
   MouseUp+=delegate{dragging=false;Capture=false;};
   syncWorker.DoWork+=delegate(object sender,DoWorkEventArgs e){e.Result=SyncEngine.Run((TimerState)e.Argument,new HttpTransport());};
   syncWorker.RunWorkerCompleted+=delegate(object sender,RunWorkerCompletedEventArgs e){
    if(IsDisposed)return;
    if(e.Error!=null){syncStatus.Text="Sync: offline / retry pending";nextSync=DateTime.UtcNow.AddSeconds(30);return;}
    var result=(SyncResult)e.Result;
    try {var updated=Store.Copy(state);foreach(var pair in result.Acknowledged)updated.Acknowledged[pair.Key]=pair.Value;if(result.Acknowledged.Count>0){store.Save(updated);state=updated;}syncStatus.Text=result.Error==null?"Sync: history saved to website":"Sync: retry pending (see details)";syncStatus.ToolTipText=result.Error??"All saved records uploaded.";}
    catch(Exception error){syncStatus.Text="Sync: local save failed / retry pending";syncStatus.ToolTipText=error.Message;}
    nextSync=DateTime.UtcNow.AddSeconds(30);if(syncAgain){syncAgain=false;BeginSync();}
   };
   Microsoft.Win32.SystemEvents.DisplaySettingsChanged+=DisplayChanged;
  }
  void DisplayChanged(object sender,EventArgs e) {if(!IsDisposed && IsHandleCreated)BeginInvoke((Action)Clamp);}
  void ApplyDisplaySize() {ClientSize=DisplayDimensions(state.DisplaySize);smallSize.Checked=state.DisplaySize=="small";largeSize.Checked=state.DisplaySize=="large";extraLargeSize.Checked=state.DisplaySize=="xlarge";Clamp();Invalidate();}
  void SetDisplaySize(string size) {
   if(size==state.DisplaySize)return;
   try {var next=Store.Copy(state);next.DisplaySize=size;store.Save(next);state=next;ApplyDisplaySize();}
   catch(Exception error){if(smoke)throw;MessageBox.Show(this,"Unable to save the display size.\n\n"+error.Message,"OR Timer size",MessageBoxButtons.OK,MessageBoxIcon.Error);}
  }
  void SetTurnoverVisibility(bool visible) {
   if(visible==state.ShowTurnoverTimer)return;
   try {var next=Store.Copy(state);next.ShowTurnoverTimer=visible;store.Save(next);state=next;showTurnover.Checked=visible;Invalidate();}
   catch(Exception error){if(smoke)throw;MessageBox.Show(this,"Unable to save the timer display.\n\n"+error.Message,"OR Timer display",MessageBoxButtons.OK,MessageBoxIcon.Error);}
  }
  void Clamp() {var area=Screen.FromRectangle(Bounds).WorkingArea;Location=new Point(Math.Max(area.Left,Math.Min(Left,area.Right-Width)),Math.Max(area.Top,Math.Min(Top,area.Bottom-Height)));}
  protected override bool ShowWithoutActivation {get{return true;}}
  protected override void OnShown(EventArgs e) {
   base.OnShown(e);var failures=new List<string>();
   for(int i=1;i<=3;i++)if(RegisterHotKey(Handle,i,0x4000|1|2|4,(uint)(0x30+i)))registered.Add(i);else failures.Add(i.ToString()+" (Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,7,0x4000|1|2|4,0x23))registered.Add(7);else failures.Add("End (Start alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,8,0x4000|1|2|4,0x61))registered.Add(8);else failures.Add("Numpad 1 (Start alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,9,0x4000|1|2|4,0x28))registered.Add(9);else failures.Add("Down (Stop / picker next; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,10,0x4000|1|2|4,0x62))registered.Add(10);else failures.Add("Numpad 2 (Stop alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,11,0x4000|1|2|4,0x22))registered.Add(11);else failures.Add("Page Down (End day alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,12,0x4000|1|2|4,0x63))registered.Add(12);else failures.Add("Numpad 3 (End day alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,13,0x4000|1|2,0x23))registered.Add(13);else failures.Add("Ctrl+Alt+End (Start alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,14,0x4000|1|2,0x28))registered.Add(14);else failures.Add("Ctrl+Alt+Down (Stop / picker next; Windows error "+Marshal.GetLastWin32Error()+")");
   if(RegisterHotKey(Handle,15,0x4000|1|2,0x22))registered.Add(15);else failures.Add("Ctrl+Alt+Page Down (End day alternative; Windows error "+Marshal.GetLastWin32Error()+")");
   for(int i=1;i<=3;i++)if(RegisterHotKey(Handle,19+i,0x4000|1|2,(uint)(0x30+i)))registered.Add(19+i);else failures.Add("Ctrl+Alt+"+i+" (Windows error "+Marshal.GetLastWin32Error()+")");
   if(smoke) {BeginInvoke((Action)Smoke);return;}
   BeginSync();
   if(failures.Count>0)MessageBox.Show(this,"These shortcuts are already in use or unavailable: "+String.Join(", ",failures)+". Use the tray menu for those actions.","OR Timer shortcuts",MessageBoxButtons.OK,MessageBoxIcon.Warning);
   if(store.Warning!=null)MessageBox.Show(this,store.Warning,"OR Timer recovery",MessageBoxButtons.OK,MessageBoxIcon.Warning);
  }
  void BeginSync() {if(smoke)return;if(syncWorker.IsBusy){syncAgain=true;return;}nextSync=DateTime.UtcNow.AddSeconds(30);try{syncStatus.Text="Sync: uploading history...";syncWorker.RunWorkerAsync(Store.Copy(state));}catch(Exception error){syncStatus.Text="Sync: retry pending";syncStatus.ToolTipText=error.Message;}}
  void Act(int action) {
   if(prompting)return;
   string name="Smoke test";
   if(action==1 && state.CurrentSession==null && !smoke) {
    prompting=true;
    try {using(var dialog=new NameDialog(true)){activePicker=dialog;try{if(dialog.ShowDialog(this)!=DialogResult.OK)return;name=dialog.AnesthetistName;}finally{activePicker=null;}}}finally{prompting=false;}
   }
   try {var next=Store.Copy(state);if(next.Apply(action,DateTime.UtcNow.Ticks,name)){store.Save(next);state=next;Invalidate();BeginSync();}}
   catch(Exception e){if(smoke)throw;MessageBox.Show(this,"The action was NOT applied because it could not be saved. The previous timer is still running.\n\n"+e.Message,"OR Timer save failed",MessageBoxButtons.OK,MessageBoxIcon.Error);}
  }
  protected override void WndProc(ref Message m) {if(m.Msg==0x0312){int id=m.WParam.ToInt32();if(id==9 || id==10 || id==14){if(activePicker!=null && !activePicker.IsDisposed)activePicker.HandleSharedDown();else Act(2);}else Act(id==7 || id==8 || id==13 || id==20?1:id==21?2:id==11 || id==12 || id==15 || id==22?3:id);return;}base.WndProc(ref m);}
  static string Duration(long seconds) {return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}",seconds/3600,(seconds/60)%60,seconds%60);}
  protected override void OnPaint(PaintEventArgs e) {
   base.OnPaint(e);long now=DateTime.UtcNow.Ticks;bool previousTurnover;long turnover=state.DisplayedTurnoverSeconds(now,out previousTurnover);DrawTimer(e.Graphics,Duration(state.SurgerySeconds(now)),Duration(turnover),state.Phase=="surgery",state.Phase=="turnover",previousTurnover);
  }
  void DrawTimer(Graphics g,string surgery,string turnover,bool surgeryActive,bool turnoverActive) {DrawTimer(g,surgery,turnover,surgeryActive,turnoverActive,false);}
  void DrawTimer(Graphics g,string surgery,string turnover,bool surgeryActive,bool turnoverActive,bool previousTurnover) {
   var drawingState=g.Save();
   try {g.ScaleTransform(ClientSize.Width/125f,ClientSize.Height/75f);DrawRow(g,"SURGERY",surgery,surgeryActive,Color.FromArgb(115,226,151),state.ShowTurnoverTimer?1:20);if(state.ShowTurnoverTimer)DrawRow(g,previousTurnover?"LAST TURNOVER":"TURNOVER",turnover,turnoverActive,Color.FromArgb(255,201,105),38);DrawFrame(g,state.ShowTurnoverTimer);}
   finally {g.Restore(drawingState);}
  }
  void DrawFrame(Graphics g,bool divider) {using(var pen=new Pen(Color.FromArgb(58,60,55))) {g.DrawRectangle(pen,0,0,124,74);if(divider)g.DrawLine(pen,6,37,118,37);}}
  void DrawRow(Graphics g,string label,string duration,bool active,Color color,int y) {
   using(var brush=new SolidBrush(active?color:Color.FromArgb(139,145,132))) {g.FillEllipse(brush,8,y+4,4,4);g.DrawString(label,labelFont,brush,16,y,StringFormat.GenericTypographic);}
   int digits=duration.Length-2, gap=1, colonWidth=5;
   int cardWidth=Math.Min(15,(111-2*colonWidth-(duration.Length-1)*gap)/digits);
   int totalWidth=digits*cardWidth+2*colonWidth+(duration.Length-1)*gap;
   int x=(125-totalWidth)/2, top=y+12, height=22;
   using(var format=new StringFormat(StringFormat.GenericTypographic)) {
    format.Alignment=StringAlignment.Center;format.LineAlignment=StringAlignment.Center;format.FormatFlags|=StringFormatFlags.NoWrap|StringFormatFlags.NoClip;format.FormatFlags&=~StringFormatFlags.LineLimit;
    foreach(char character in duration) {
     if(character==':') {
      using(var dot=new SolidBrush(active?Color.FromArgb(217,214,195):Color.FromArgb(139,140,128))) {g.FillRectangle(dot,x+2,top+7,2,2);g.FillRectangle(dot,x+2,top+14,2,2);}
      x+=colonWidth+gap;continue;
     }
     using(var upper=new SolidBrush(Color.FromArgb(52,54,49)))g.FillRectangle(upper,x,top,cardWidth,height/2);
     using(var lower=new SolidBrush(Color.FromArgb(39,41,37)))g.FillRectangle(lower,x,top+height/2,cardWidth,height-height/2);
     using(var border=new Pen(Color.FromArgb(8,9,8)))g.DrawRectangle(border,x,top,cardWidth-1,height-1);
     using(var highlight=new Pen(Color.FromArgb(75,78,69)))g.DrawLine(highlight,x+1,top+1,x+cardWidth-2,top+1);
     using(var ink=new SolidBrush(active?Color.FromArgb(244,240,218):Color.FromArgb(188,187,169)))g.DrawString(character.ToString(),timeFont,ink,new RectangleF(x,top,cardWidth,height),format);
     using(var seam=new Pen(Color.FromArgb(17,18,16)))g.DrawLine(seam,x,top+height/2,x+cardWidth-1,top+height/2);
     using(var hinge=new Pen(Color.FromArgb(110,111,97))) {g.DrawLine(hinge,x,top+height/2,x+1,top+height/2);g.DrawLine(hinge,x+cardWidth-2,top+height/2,x+cardWidth-1,top+height/2);}
     x+=cardWidth+gap;
    }
   }
  }
  void Export() {using(var dialog=new SaveFileDialog {Filter="CSV files (*.csv)|*.csv",FileName="OR-Timer-"+DateTime.Now.ToString("yyyy-MM-dd")+".csv"})if(dialog.ShowDialog(this)==DialogResult.OK)try{File.WriteAllText(dialog.FileName,Store.Csv(state),new UTF8Encoding(true));}catch(Exception e){MessageBox.Show(this,e.Message,"Export failed");}}
  void Smoke() {
   try {
    NameDialog.VerifyPicker();
    using(var picker=new NameDialog(true)) {
     activePicker=picker;
     try {
      Exception pickerFailure=null;
      picker.Shown+=delegate{picker.BeginInvoke((Action)delegate{
       try {
        Tests.Check(picker.RegisteredShortcutCount==4,"picker shares Down with timer without shortcut conflict");
        SendMessage(Handle,0x0312,new IntPtr(9),IntPtr.Zero);
        Tests.Check(picker.AnesthetistName==".surgi - Dr. Chan" && state.Phase=="idle","Down navigates modal picker instead of stopping");
        SendMessage(Handle,0x0312,new IntPtr(10),IntPtr.Zero);
        Tests.Check(picker.AnesthetistName==".surgi - Dr. Taylor","numpad 2 navigates modal picker");
        SendMessage(Handle,0x0312,new IntPtr(14),IntPtr.Zero);
        Tests.Check(picker.AnesthetistName=="Dr. Quach" && state.Phase=="idle","Ctrl+Alt+Down navigates open modal picker");
        using(var bmp=new Bitmap(picker.Width,picker.Height)){picker.DrawToBitmap(bmp,new Rectangle(0,0,picker.Width,picker.Height));bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-picker.png"));}
        SendMessage(picker.Handle,0x0312,new IntPtr(6),IntPtr.Zero);
       }catch(Exception error){pickerFailure=error;picker.Close();}
      });};
      var result=picker.ShowDialog(this);
      if(pickerFailure!=null)throw pickerFailure;
      Tests.Check(result==DialogResult.OK,"modal picker confirms after shared Down navigation");
     }finally{activePicker=null;}
    }
    smallSize.PerformClick();Tests.Check(ClientSize==new Size(120,80) && smallSize.Checked && !largeSize.Checked,"Small menu applies 120 x 80");
    Tests.Check(store.Load().DisplaySize=="small","size preference persisted");
    using(var resumed=new TimerWindow(store,true)){Tests.Check(resumed.ClientSize==new Size(120,80),"restart restores chosen size");}
    using(var bmp=new Bitmap(Width,Height)){using(var g=Graphics.FromImage(bmp)){g.Clear(BackColor);DrawTimer(g,"12:34:56","00:08:23",true,false);}bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-small-preview.png"));}
    largeSize.PerformClick();Tests.Check(ClientSize==new Size(420,280) && largeSize.Checked && !smallSize.Checked,"Large menu applies 420 x 280");
    extraLargeSize.PerformClick();Tests.Check(ClientSize==new Size(630,420) && extraLargeSize.Checked && !largeSize.Checked && !smallSize.Checked,"Extra large menu applies 630 x 420");
    Tests.Check(store.Load().DisplaySize=="xlarge","extra large preference persisted");
    using(var resumed=new TimerWindow(store,true)){Tests.Check(resumed.ClientSize==new Size(630,420),"restart restores extra large");}
    using(var bmp=new Bitmap(Width,Height)){using(var g=Graphics.FromImage(bmp)){g.Clear(BackColor);DrawTimer(g,"12:34:56","00:08:23",true,false,true);}bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-xlarge-preview.png"));}
    largeSize.PerformClick();Tests.Check(ClientSize==new Size(420,280) && !extraLargeSize.Checked,"Large restored from extra large");
    Tests.Check(showTurnover.Checked,"both timers shown by default");showTurnover.PerformClick();Tests.Check(!state.ShowTurnoverTimer && !showTurnover.Checked && ClientSize==new Size(420,280),"surgery-only choice keeps selected size");
    Tests.Check(!store.Load().ShowTurnoverTimer,"surgery-only preference saved");
    using(var resumed=new TimerWindow(store,true)){Tests.Check(!resumed.state.ShowTurnoverTimer && !resumed.showTurnover.Checked,"restart restores surgery-only display");}
    using(var bmp=new Bitmap(Width,Height)){using(var g=Graphics.FromImage(bmp)){g.Clear(BackColor);DrawTimer(g,"12:34:56","00:08:23",true,false);}bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-surgery-only.png"));}
    smallSize.PerformClick();Tests.Check(ClientSize==new Size(120,80) && !state.ShowTurnoverTimer,"Small surgery-only keeps visibility preference");
    using(var bmp=new Bitmap(Width,Height)){using(var g=Graphics.FromImage(bmp)){g.Clear(BackColor);DrawTimer(g,"12:34:56","00:08:23",true,false);}bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-small-surgery-only.png"));}
    largeSize.PerformClick();Tests.Check(ClientSize==new Size(420,280) && !state.ShowTurnoverTimer,"Large surgery-only keeps visibility preference");
    showTurnover.PerformClick();Tests.Check(state.ShowTurnoverTimer && showTurnover.Checked,"both timers restored");
    Tests.Check(TopMost && !ShowInTaskbar && FormBorderStyle==FormBorderStyle.None,"window flags");Tests.Check(registered.Count==15,"all global shortcuts, Ctrl+Alt+1/2/3 and keypad alternatives registered");
    Tests.Check(Icon!=null && tray.Icon==trayIcon && trayIcon.Width==SystemInformation.SmallIconSize.Width,"custom executable and tray icon loaded");
    using(var bmp=new Bitmap(Width,Height)) {using(var g=Graphics.FromImage(bmp)){g.Clear(BackColor);DrawTimer(g,"12:34:56","00:08:23",true,false);}bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-flip-preview.png"));}
    SendMessage(Handle,0x0312,new IntPtr(7),IntPtr.Zero);Tests.Check(state.Phase=="surgery" && state.CurrentSession.Cases.Count==1,"End-key Start alternative");
    long runningStart=state.CurrentCase.Start;smallSize.PerformClick();largeSize.PerformClick();showTurnover.PerformClick();showTurnover.PerformClick();Tests.Check(state.Phase=="surgery" && state.CurrentCase.Start==runningStart && state.CurrentSession.Cases.Count==1,"display preferences preserve running timer");
    SendMessage(Handle,0x0312,new IntPtr(8),IntPtr.Zero);Tests.Check(state.CurrentSession.Cases.Count==1,"Numpad Start alternative does not duplicate active case");
    SendMessage(Handle,0x0312,new IntPtr(1),IntPtr.Zero);Tests.Check(state.Phase=="surgery" && state.CurrentSession.Cases.Count==1,"original Start remains safe");
    using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-surgery.png"));}
    SendMessage(Handle,0x0312,new IntPtr(9),IntPtr.Zero);Tests.Check(state.Phase=="turnover","Down stops surgery");
    SendMessage(Handle,0x0312,new IntPtr(2),IntPtr.Zero);Tests.Check(state.Phase=="turnover" && state.CurrentSession.Cases.Count==1,"original Stop remains safe");
    using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-turnover.png"));}
    SendMessage(Handle,0x0312,new IntPtr(11),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[0].End.HasValue,"Page Down ends day");
    SendMessage(Handle,0x0312,new IntPtr(8),IntPtr.Zero);Tests.Check(state.Phase=="surgery" && state.Sessions.Count==2,"Numpad 1 starts a new day");
    SendMessage(Handle,0x0312,new IntPtr(10),IntPtr.Zero);Tests.Check(state.Phase=="turnover","numpad 2 stops surgery");
    SendMessage(Handle,0x0312,new IntPtr(12),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[1].End.HasValue,"numpad 3 ends day");
    SendMessage(Handle,0x0312,new IntPtr(1),IntPtr.Zero);Tests.Check(state.Phase=="surgery","original Start starts new day");
    SendMessage(Handle,0x0312,new IntPtr(2),IntPtr.Zero);Tests.Check(state.Phase=="turnover","original Stop ends surgery");
    SendMessage(Handle,0x0312,new IntPtr(3),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[2].End.HasValue,"original End day retained");
    SendMessage(Handle,0x0312,new IntPtr(13),IntPtr.Zero);Tests.Check(state.Phase=="surgery" && state.Sessions.Count==4,"Ctrl+Alt+End starts surgery without Shift");
    SendMessage(Handle,0x0312,new IntPtr(13),IntPtr.Zero);Tests.Check(state.CurrentSession.Cases.Count==1,"repeated Start does not duplicate surgery");
    showTurnover.PerformClick();SendMessage(Handle,0x0312,new IntPtr(14),IntPtr.Zero);Tests.Check(!state.ShowTurnoverTimer && state.Phase=="turnover" && state.CurrentCase.End.HasValue && state.CurrentCase.TurnoverStarted,"hidden turnover timing continues when surgery stops");
    Tests.Check(!store.Load().ShowTurnoverTimer && store.Load().Phase=="turnover","hidden turnover state persists with display preference");
    long stoppedAt=state.CurrentCase.End.Value;SendMessage(Handle,0x0312,new IntPtr(14),IntPtr.Zero);Tests.Check(state.CurrentCase.End.Value==stoppedAt,"repeated Stop preserves recorded end time");
    SendMessage(Handle,0x0312,new IntPtr(15),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[3].End.HasValue,"Ctrl+Alt+Page Down ends day from turnover");
    long dayEndedAt=state.Sessions[3].End.Value;SendMessage(Handle,0x0312,new IntPtr(15),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions.Count==4 && state.Sessions[3].End.Value==dayEndedAt,"repeated End day is harmless");
    SendMessage(Handle,0x0312,new IntPtr(13),IntPtr.Zero);SendMessage(Handle,0x0312,new IntPtr(15),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[4].Cases[0].End.HasValue,"Ctrl+Alt+Page Down finalizes running surgery");
    Tests.Check(!state.ShowTurnoverTimer,"End day preserves surgery-only preference");showTurnover.PerformClick();
    SendMessage(Handle,0x0312,new IntPtr(20),IntPtr.Zero);Tests.Check(state.Phase=="surgery" && state.Sessions.Count==6,"Ctrl+Alt+1 starts surgery");
    SendMessage(Handle,0x0312,new IntPtr(21),IntPtr.Zero);Tests.Check(state.Phase=="turnover","Ctrl+Alt+2 stops surgery");
    SendMessage(Handle,0x0312,new IntPtr(20),IntPtr.Zero);bool shownPrevious;state.DisplayedTurnoverSeconds(DateTime.UtcNow.Ticks,out shownPrevious);Tests.Check(state.Phase=="surgery" && state.CurrentSession.Cases.Count==2 && shownPrevious,"last turnover stays displayed after next Start");
    using(var bmp=new Bitmap(Width,Height)){DrawToBitmap(bmp,new Rectangle(0,0,Width,Height));bmp.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-last-turnover.png"));}
    SendMessage(Handle,0x0312,new IntPtr(22),IntPtr.Zero);Tests.Check(state.Phase=="idle" && state.Sessions[5].End.HasValue,"Ctrl+Alt+3 ends day");
    File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-test-result.txt"),"PASS: Ctrl+Alt+1/2/3, extra large size, last turnover display, surgery-only toggle and restart preference, hidden turnover still recorded, size presets, active timing preserved, fifteen global registrations, picker routing and all timer transitions.");
   }catch(Exception e){Environment.ExitCode=1;File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"smoke-test-result.txt"),"FAIL: "+e);}
   finally{Close();}
  }
  protected override void Dispose(bool disposing) {if(disposing){Microsoft.Win32.SystemEvents.DisplaySettingsChanged-=DisplayChanged;foreach(int id in registered)UnregisterHotKey(Handle,id);clock.Dispose();tray.Visible=false;tray.Dispose();Icon=null;trayIcon.Dispose();windowIcon.Dispose();menu.Dispose();labelFont.Dispose();timeFont.Dispose();}base.Dispose(disposing);}
 }
 public static class Tests {
  public static void Check(bool ok,string name){if(!ok)throw new Exception("Failed: "+name);}
  public static void Run(string dir) {
   var legacy=new Store(Path.Combine(dir,"legacy"));File.WriteAllText(legacy.PathName,"{\"Version\":1,\"Phase\":\"idle\",\"DisplaySize\":\"small\",\"Acknowledged\":{},\"Sessions\":[]}");Tests.Check(legacy.Load().ShowTurnoverTimer && legacy.Load().DisplaySize=="small","older state preserves size and defaults to both timers");
   long t=new DateTime(2026,10,17,12,0,0,DateTimeKind.Utc).Ticks;long sec=TimeSpan.TicksPerSecond;var s=new TimerState();
   var precise=new TimerState();precise.Apply(1,t+9000);precise.Apply(2,t+sec+1000);Check(precise.CurrentCase.Start==t && precise.CurrentCase.End==t+sec && precise.SurgerySeconds(t+2*sec)==1,"sub-millisecond timestamps match JavaScript duration precision");
   Check(!s.Apply(2,t)&&!s.Apply(3,t),"idle actions are harmless");Check(s.Apply(1,t),"start");Check(!s.Apply(1,t+sec),"duplicate start");Check(s.SurgerySeconds(t+61*sec)==61,"elapsed");
   Check(s.Apply(2,t+120*sec),"end");Check(!s.Apply(2,t+125*sec),"duplicate end");Check(s.SurgerySeconds(t+130*sec)==120 && s.TurnoverSeconds(t+130*sec)==10,"both durations");
   var store=new Store(dir);store.Save(s);s=store.Load();Check(s.Phase=="turnover" && s.TurnoverSeconds(t+150*sec)==30,"restart resumes");
   Check(s.Apply(1,t+180*sec),"next case");Check(s.CurrentSession.Cases[0].TurnoverEnd==t+180*sec,"turnover finalized");bool prev;Check(s.DisplayedTurnoverSeconds(t+200*sec,out prev)==60 && prev,"previous turnover stays displayed during next surgery");Check(s.Apply(3,t+240*sec),"endday during surgery");Check(s.Sessions[0].Cases[1].End==t+240*sec && !s.Sessions[0].Cases[1].TurnoverEnd.HasValue,"end day preserves final surgery");Check(!s.Apply(3,t+250*sec),"duplicate end day");
   Check(s.Apply(1,t+300*sec) && s.Sessions.Count==2,"new session");s.Apply(2,t+360*sec);s.Apply(3,t+390*sec);Check(s.Sessions[1].Cases[0].TurnoverEnd==t+390*sec,"end day during turnover");
   SyncTests.Run(s);
   string csv=Store.Csv(s);Check(csv.Contains(",120,") && csv.Contains(",30\r\n") && csv.Split('\n').Length==5,"CSV history values");store.Save(s);Check(store.Load().Sessions.Count==2,"atomic replacement");
   File.WriteAllText(store.PathName,"broken");var recovery=new Store(dir);Check(recovery.Load().Phase=="turnover" && recovery.Warning!=null,"backup recovery");Check(Directory.GetFiles(dir,"*.corrupt-*").Length==1,"corrupt file preserved");
   File.WriteAllText(store.PathName,"broken");File.WriteAllText(store.PathName+".bak","broken too");bool failed=false;try{store.Load();}catch(InvalidDataException){failed=true;}Check(failed && File.ReadAllText(store.PathName)=="broken","both corrupt fail without overwrite");
  }
 }
 static class Program {
  [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(IntPtr context);
  static void EnableDpi(){try{if(SetProcessDpiAwarenessContext(new IntPtr(-4)))return;}catch(EntryPointNotFoundException){}SetProcessDPIAware();}
  [STAThread]static void Main(string[] args) {
   bool self=Array.IndexOf(args,"--self-test")>=0,smoke=Array.IndexOf(args,"--smoke-test")>=0,picker=Array.IndexOf(args,"--picker-smoke-test")>=0;string temporary=null;
   try {
    if(self || smoke)temporary=Path.Combine(Path.GetTempPath(),"OR-Timer-Test-"+Guid.NewGuid().ToString("N"));
    if(self) {Tests.Run(temporary);File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"self-test-result.txt"),"PASS: deterministic transitions, repeated actions, durations, restart, day archival, CSV, atomic replacement, corruption recovery, mock sync ordering, acknowledgments, offline retry and identity checks.");return;}
    if(picker){EnableDpi();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);bool foregroundVerified=NameDialog.VerifyGlobalPicker();File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"picker-smoke-test-result.txt"),"PASS: picker selection guards and boundaries, six global picker registrations (Ctrl+Shift+Alt and Ctrl+Alt), plain Up/Down keys, WM_HOTKEY navigation and confirmation while picker is not foreground, shortcuts released after closing. "+(foregroundVerified?"Foreground window remained unchanged during navigation.":"LIMITATION: foreground desktop unavailable (GetForegroundWindow returned 0); another foreground app could not be verified.")+" No system keyboard injection or production data access.");return;}
    bool first;using(var mutex=new Mutex(true,smoke?"Local\\OR-Timer-Smoke-"+Guid.NewGuid():"Local\\OR-Timer-Desktop-v1",out first)) {
     if(!first){MessageBox.Show("OR Timer is already running. Use its system tray icon.","OR Timer");return;}
     EnableDpi();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
     Application.Run(new TimerWindow(new Store(temporary??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"OR Timer")),smoke));
    }
   }catch(Exception e){Environment.ExitCode=1;if(self||smoke||picker)File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,self?"self-test-result.txt":picker?"picker-smoke-test-result.txt":"smoke-test-result.txt"),"FAIL: "+e);else MessageBox.Show(e.Message,"OR Timer could not start",MessageBoxButtons.OK,MessageBoxIcon.Error);}
   finally {if(temporary!=null && Directory.Exists(temporary))Directory.Delete(temporary,true);}
  }
 }
}
