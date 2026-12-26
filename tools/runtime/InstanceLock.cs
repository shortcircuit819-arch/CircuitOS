using System.Text.Json.Nodes;

namespace CircuitOS.Runtime;

// Lets one copy of CircuitOS use a data folder at a time. Two copies would each read the viewer file,
// add their own pull and overwrite the other's. The lock is an open file handle, so Windows releases
// it even if the app crashes.
internal sealed class InstanceLock : IDisposable
{
    private const string LockName = ".circuitos.lock";
    private const string InfoName = ".circuitos.instance.json";
    private readonly string _root;
    private FileStream? _handle;

    private InstanceLock(string root, FileStream handle) { _root = root; _handle = handle; }

    public static InstanceLock? TryAcquire(string dataRoot)
    {
        Directory.CreateDirectory(dataRoot);
        try
        {
            return new InstanceLock(dataRoot, new FileStream(Path.Combine(dataRoot, LockName),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException) { return null; }
    }

    // Tells a second launch where to find this one.
    public void Announce(int port)
    {
        try { File.WriteAllText(Path.Combine(_root, InfoName), new JsonObject { ["port"] = port }.ToJsonString()); }
        catch { }
    }

    public static int? RunningPort(string dataRoot)
    {
        try
        {
            var info = JsonNode.Parse(File.ReadAllText(Path.Combine(dataRoot, InfoName))) as JsonObject;
            var port = JsonUtil.Long(info, "port");
            return port is > 0 and <= 65535 ? (int)port : null;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        if (_handle is null) return;
        try { File.Delete(Path.Combine(_root, InfoName)); } catch { }
        _handle.Dispose();
        _handle = null;
    }
}
