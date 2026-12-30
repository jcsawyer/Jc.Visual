using System.Diagnostics;

if (args[0] == "child")
{
    var target = Path.Combine(args[1], "child.pid");
    var temp = target + ".tmp";
    await File.WriteAllTextAsync(temp, Environment.ProcessId.ToString());
    File.Move(temp, target);
    await Task.Delay(Timeout.Infinite);
    return 0;
}
var source = args[1];
var bundle = Environment.GetEnvironmentVariable("JCV_BUNDLE") ?? throw new InvalidOperationException("JCV_BUNDLE missing.");
foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
{
    var destination = Path.Combine(bundle, Path.GetRelativePath(source, path));
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.Copy(path, destination);
}
Console.WriteLine(new string('o', 20000));
Console.Error.WriteLine(new string('e', 20000));
Console.WriteLine("READY");
if (args[0] == "tree")
{
    var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { UseShellExecute = false };
    psi.ArgumentList.Add(typeof(Jc.Visual.TestProducer.Marker).Assembly.Location);
    psi.ArgumentList.Add("child"); psi.ArgumentList.Add(source);
    using var child = Process.Start(psi)!;
    await child.WaitForExitAsync();
}
if (args[0] == "wait") await Task.Delay(Timeout.Infinite);
return args[0] == "fail" ? 7 : 0;

namespace Jc.Visual.TestProducer { public sealed class Marker; }
