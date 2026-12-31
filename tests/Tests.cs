using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.IO;
using AiUsageTaskbar;
static class Tests {
  static int bad;
  static void Eq(object a, object b, string n) { if (!Equals(a,b)) { bad++; Console.WriteLine("FAIL "+n+": "+a+" != "+b); } else Console.WriteLine("ok "+n); }
  static string Msg(Action a) { try { a(); return "none"; } catch (UsageException e) { return e.Message; } }
  static int Main(string[] args) {
    var now = new DateTime(2026,12,31,4,0,0,DateTimeKind.Utc);
    var c = ClaudeSource.Parse("{\"five_hour\":{\"utilization\":37.9,\"resets_at\":\"2026-12-31T06:30:00.123+00:00\"},\"seven_day\":{\"utilization\":72,\"resets_at\":\"2027-01-03T00:00:00Z\"},\"limits\":[]}", now);
    Eq(Render.Percent(c.FiveHour, now), "37", "claude 5h rounds down"); Eq(c.Week.Percent, 72.0, "claude week");
    Eq(c.FiveHour.ResetsAtUtc.Value.Hour, 6, "claude reset is UTC");
    var idle = ClaudeSource.Parse("{\"five_hour\":null,\"seven_day\":{\"utilization\":5,\"resets_at\":null}}", now);
    Eq(Render.Percent(idle.FiveHour, now), "0", "claude idle window is 0");
    Eq(Msg(() => ClaudeSource.Parse("{\"x\":1}", now)), "Claude 用量格式已變更", "claude unknown shape");
    long r = (long)(now.AddHours(3) - new DateTime(1970,1,1)).TotalSeconds;
    var x = CodexSource.Parse("{\"plan_type\":\"plus\",\"rate_limit\":{\"primary_window\":{\"used_percent\":12,\"limit_window_seconds\":18000,\"reset_at\":"+r+"},\"secondary_window\":{\"used_percent\":91,\"limit_window_seconds\":604800,\"reset_at\":"+(r+200000)+"}}}", now);
    Eq(x.FiveHour.Percent, 12.0, "codex 5h"); Eq(x.Week.Percent, 91.0, "codex week"); Eq(x.FiveHour.ResetsAtUtc, (DateTime?)now.AddHours(3), "codex reset");
    var only = CodexSource.Parse("{\"rate_limit\":{\"primary_window\":{\"used_percent\":8,\"limit_window_seconds\":604800,\"reset_at\":"+r+"},\"secondary_window\":null}}", now);
    Eq(only.FiveHour, null, "codex week-only has no 5h"); Eq(only.Week.Percent, 8.0, "codex week-only");
    Eq(Render.Percent(x.FiveHour, now.AddHours(4)), "–", "expired window is unknown");
    string ok = "{\"timestamp\":\"2026-12-31T03:00:00Z\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"used_percent\":44.0,\"window_minutes\":300,\"resets_at\":"+r+"},\"secondary\":{\"used_percent\":55.0,\"window_minutes\":10080,\"resets_at\":"+r+"}}}}";
    var log = CodexSource.LastInLog("cut\"rate_limits\"}\n"+ok+"\n"+ok.Replace("\"codex\"","\"codex_other\"").Replace("44.0","1.0")+"\n{\"payload\":{\"rate_lim", now);
    Eq(log.FiveHour.Percent, 44.0, "log fallback skips other limits and cut lines"); Eq(log.FetchedAtUtc.Hour, 3, "log keeps its own time");
    var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
    var cl = new ClaudeSource(dir);
    Eq(Msg(() => cl.ReadToken(now)), "尚未登入，請按右鍵選「登入 Claude」", "no credentials");
    File.WriteAllText(cl.CredentialPath, "{\"claudeAiOauth\":{\"accessToken\":\"t\",\"expiresAt\":1000}}");
    Eq(Msg(() => cl.ReadToken(now)), "登入已過期，請開啟一次 Claude Code", "expired token");
    File.WriteAllText(cl.CredentialPath, "{\"claudeAiOauth\":{\"accessToken\":\"t\",\"expiresAt\":4102444800000}}");
    Eq(cl.ReadToken(now), "t", "valid token");
    Directory.CreateDirectory(Path.Combine(dir,"claude-code","2.1.9")); Directory.CreateDirectory(Path.Combine(dir,"claude-code","2.1.10"));
    foreach (var v in new[]{"2.1.9","2.1.10"}) File.WriteAllText(Path.Combine(dir,"claude-code",v,"claude.exe"), "");
    Eq(ClaudeCli.Newest(Path.Combine(dir,"claude-code")), Path.Combine(dir,"claude-code","2.1.10","claude.exe"), "newest bundled CLI by version");
    var nested = Path.Combine(dir,"claude-code","2.1.358","30b9"); Directory.CreateDirectory(nested); File.WriteAllText(Path.Combine(nested,"claude.exe"), "");
    Eq(ClaudeCli.Newest(Path.Combine(dir,"claude-code")), Path.Combine(nested,"claude.exe"), "bundled CLI one folder deeper");
    Func<bool,bool,float,int> width = (f5,wk,ex) => { using (var b = Render.Bar(new List<Row>{ new Row{Name="Codex",Usage=x,ShowFiveHour=f5,ShowWeek=wk} },1,false,now,ex)) return b.Width; };
    Eq(width(true,false,0) < width(true,true,0), true, "one item is narrower");
    Eq(Math.Abs(width(true,true,10) - width(true,true,0) - 40) <= 1, true, "extra width goes to each of 4 gaps");
    Eq(width(true,true,-99), width(true,true,Render.MinExtra), "width has a minimum");
    Func<int,bool,int> styled = (sz,bd) => { using (var b = Render.Bar(new List<Row>{ new Row{Name="Codex",Usage=x} },1,false,now,0,new TextStyle{Size=sz,Bold=bd,Family="No Such Font"})) return b.Width; };
    Eq(styled(0,true) < styled(1,true) && styled(1,true) < styled(2,true), true, "text sizes, unknown font falls back");
    Eq(styled(1,false) <= styled(1,true), true, "regular weight");
    Eq(new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<State>("{\"Offset\":5,\"Last\":{}}").Text.Size, 2, "old settings file gets text defaults");
    Eq(Render.Percent(new Window{Percent=58}, now, true), "42", "remaining matches Codex's own screen");
    Eq(Render.Percent(new Window{Percent=99.6}, now, true), "1", "0 left only at the limit");
    Eq(new State().Remaining, true, "shows remaining by default");
    Eq(Render.Gaps(new List<Row>{ new Row(), new Row{ShowWeek=false} }), 7, "gap count");
    if (args.Length > 0) { var l = new[]{ new[]{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x,ShowFiveHour=false}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c} }, new[]{ new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c,ShowWeek=false} }, new[]{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c} }, new[]{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c} } };
      using (var o = new Bitmap(800,400)) using (var g = Graphics.FromImage(o)) { g.Clear(Color.FromArgb(32,34,38)); for (int k=0;k<4;k++) using (var b=Render.Bar(l[k],2,false,now,k==2?-2:k==3?14:0)) g.DrawImage(b,20,10+k*95,b.Width,b.Height); o.Save(Path.Combine(args[0],"options.png"),ImageFormat.Png); } }
    if (args.Length > 0) { using (var b=Render.Bar(new List<Row>{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c} },1,false,now)) Console.WriteLine("bar at 100%: "+b.Width+"x"+b.Height); } if (args.Length > 0) foreach (var light in new[]{false,true}) {
      var rows = new List<Row>{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=c} };
      var stale = new List<Row>{ new Row{Name="Codex",Accent=Render.CodexAccent,Usage=x,Remaining=true}, new Row{Name="Claude",ShortName="Claud",Accent=Render.ClaudeAccent,Usage=new Usage{FiveHour=new Window{Percent=100},Week=new Window{Percent=100}},Stale=true,Error="登入已過期，請開啟一次 Claude Code"} };
      using (var o = new Bitmap(1300,760)) using (var g = Graphics.FromImage(o)) {
        g.Clear(light?Color.FromArgb(235,238,242):Color.FromArgb(32,34,38)); int i=0;
        foreach (var set in new[]{rows,stale}) { using (var b=Render.Bar(set,2,light,now)) g.DrawImage(b,20,20+i*80,b.Width,b.Height); using (var p=Render.Panel(set,1.8f,light,now)) g.DrawImage(p,20+i*620,200,p.Width,p.Height); i++; }
        o.Save(Path.Combine(args[0], light?"light.png":"dark.png"), ImageFormat.Png); }
    }
    Console.WriteLine(bad==0?"ALL PASS":bad+" FAILED"); return bad;
  }
}
