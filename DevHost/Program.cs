// ModStash 3.8.12
using SptModManager.Core;
class Host : IHostBridge {
  public string PickFolder(string t) => null;
  public void OpenExternal(string u) => Console.WriteLine("OPEN " + u);
  public void SaveSettings(Settings s) { }
}
class P { static void Main(string[] a) {
  var srv = new UiServer(new Settings { UpdateRepo = Environment.GetEnvironmentVariable("UPDATE_REPO") }, new Host(), null, int.Parse(a[1]));
  srv.AnyRunning = _ => false;
  if (Environment.GetEnvironmentVariable("GH_API") is string gh) SelfUpdate.ApiBase = gh;
  srv.Start(a[0]);
  Console.WriteLine(srv.Url + "?t=" + srv.Token);
  File.WriteAllText(a[2], srv.Url + "?t=" + srv.Token);
  Thread.Sleep(Timeout.Infinite);
} }
