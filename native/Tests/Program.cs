using MusicSync;

await UpdateChecks.Run();
Console.WriteLine("Signed update checks passed.");
WindowsChecks.Run();
DuplicateChecks.Run();
await ConfigChecks.Run();
await AudioChecks.Run();
Console.WriteLine("Windows integration, duplicate, configuration and audio checks passed.");
await ParityChecks.Run();
await EngineChecks.Run();
Console.WriteLine("Journal parity and end-to-end sync checks passed.");
