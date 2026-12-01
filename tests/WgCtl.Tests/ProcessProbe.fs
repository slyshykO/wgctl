module WgCtl.Tests.ProcessProbe

open System
open System.Threading

// Executed directly by process integration tests, never by the production CLI.
[<EntryPoint>]
let main arguments =
    match Array.toList arguments with
    | "echo" :: values ->
        for value in values do
            Console.WriteLine(Convert.ToBase64String(Text.Encoding.UTF8.GetBytes value))

        0
    | [ "flood" ] ->
        let block = String('x', 4096)

        for _ in 1..64 do
            Console.Out.Write block
            Console.Error.Write block

        7
    | [ "overflow" ] ->
        let block = String('x', 4096)

        for _ in 1..2048 do
            Console.Out.Write block

        0
    | [ "stdin" ] ->
        if Console.In.Read() = -1 then
            Console.Out.Write "EOF"

        0
    | [ "orphan-pipe" ]
    | [ "tree"; _ ] ->
        let host =
            (Environment.GetEnvironmentVariable "DOTNET_HOST_PATH": string | null)
            |> Option.ofObj
            |> Option.defaultValue "dotnet"

        let info = Diagnostics.ProcessStartInfo(host)
        info.UseShellExecute <- false
        info.ArgumentList.Add(Reflection.Assembly.GetExecutingAssembly().Location)
        info.ArgumentList.Add(if arguments.[0] = "tree" then "sleep" else "short-sleep")
        use child = new Diagnostics.Process()
        child.StartInfo <- info
        child.Start() |> ignore

        if arguments.[0] = "tree" then
            let path = arguments.[1]
            IO.File.WriteAllText(path + ".tmp", $"{Environment.ProcessId},{child.Id}")
            IO.File.Move(path + ".tmp", path)
            Thread.Sleep 30000

        0
    | [ "short-sleep" ] ->
        Thread.Sleep 3000
        0
    | [ "sleep" ] ->
        Thread.Sleep 30000
        0
    | _ -> 2
