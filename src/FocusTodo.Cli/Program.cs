using System.Text;

namespace FocusTodo.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try { Console.InputEncoding = utf8; }
        catch (IOException) { }
        Console.OutputEncoding = utf8;

        var result = await CliApp.RunAsync(args);
        if (result.Stdout.Length > 0)
            await Console.Out.WriteAsync(result.Stdout);
        if (result.Stderr.Length > 0)
            await Console.Error.WriteAsync(result.Stderr);
        return result.ExitCode;
    }
}
