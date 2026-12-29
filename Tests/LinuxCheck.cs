using GlideDesk;
using System.Diagnostics;

static class LinuxCheck
{
    public static async Task Run()
    {
        if (Environment.GetEnvironmentVariable("DISPLAY") != ":187" ||
            Environment.GetEnvironmentVariable("GLIDEDESK_TEST_XVFB") != "yes")
            throw new Exception("Run exclusively inside the isolated test display.");
        static string Execute(string args)
        {
            using var p = Process.Start(new ProcessStartInfo("xdotool", args) { RedirectStandardOutput = true })!;
            var s = p.StandardOutput.ReadToEnd(); p.WaitForExit();
            if (p.ExitCode != 0) throw new Exception(args);
            return s;
        }
        using var d = new X11Device();
        var target = new Target(); var router = new Router(d, new Options { Dwell = 30 }, _ => target, _ => { });
        using var stop = new CancellationTokenSource();
        Execute("mousemove 320 200");
        var run = Task.Run(() => d.Run(router, stop.Token));
        await Task.Delay(100);
        Execute("mousemove 1023 380");
        await Task.Delay(300);
        Execute("mousemove_relative 40 8 key a click 1 click 4");
        await Task.Delay(170);
        Execute("key ctrl+alt+Escape");
        await Task.Delay(200);
        stop.Cancel(); await run;
        Console.WriteLine(string.Join(" ", target.Events));
        foreach (var op in new[] { Op.Enter, Op.Move, Op.Key, Op.Button, Op.Wheel, Op.Leave })
            if (!target.Events.Any(f => f.Op == op)) throw new Exception("Missing " + op);
        var receiver = new Receiver(d);
        receiver.Apply(new(Op.Enter, 404, 333));
        receiver.Apply(new(Op.Key, 29, 1)); receiver.Apply(new(Op.Key, 56, 1)); receiver.Apply(new(Op.Key, 1, 1));
        if (!d.PanicPressed()) throw new Exception("Keys missing");
        receiver.Reset();
        if (d.PanicPressed()) throw new Exception("Stuck keys");
        var location = Execute("getmouselocation");
        if (!location.Contains("x:404 y:333")) throw new Exception(location);
        Console.WriteLine("X11 capture, injection, release and escape checks passed.");
    }
}
