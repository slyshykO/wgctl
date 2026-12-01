module WgCtl.Tests.Tests

open System
open System.Diagnostics
open System.IO
open System.Reflection
open System.Threading
open System.Threading.Tasks
open WgCtl.Cli
open WgCtl.Transport
open WgCtl.WireGuard
open Xunit

let private keyA = Convert.ToBase64String(Array.create 32 1uy)
let private keyB = Convert.ToBase64String(Array.create 32 2uy)

let private options =
    {
        Interface = None
        UseSudo = false
        Timeout = TimeSpan.FromSeconds 10.
    }

let private success text =
    Ok
        {
            ExitCode = 0
            StandardOutput = text
            StandardError = ""
        }

let private unwrap =
    function
    | Ok value -> value
    | Error error -> failwith $"Unexpected error: {error}"

let private fixture =
    [
        "wg0 wg1\n"
        $"wg0\t{keyA}\t[2001:db8::1]:1234\nwg0\t{keyB}\t(none)\n"
        $"wg0\t{keyB}\t0\nwg0\t{keyA}\t1700000000\n"
        $"wg0\t{keyA}\t18446744073709551615\t456\nwg0\t{keyB}\t0\t0\n"
    ]

type FakeExecutor(responses: Result<CommandOutput, ExecutionError> list) =
    let pending = Collections.Generic.Queue<_>(responses)
    let calls = ResizeArray<Command * TimeSpan * CancellationToken>()
    member _.Calls = List.ofSeq calls

    interface ICommandExecutor with
        member _.Execute(command, timeout, token) =
            calls.Add(command, timeout, token)

            if pending.Count = 0 then
                failwith "Unexpected command execution."

            Task.FromResult(pending.Dequeue())

let private fake () =
    FakeExecutor(fixture |> List.map success)

let private invoke executor args =
    task {
        use output = new StringWriter()
        use errors = new StringWriter()
        let! code = Program.mainWith executor output errors CancellationToken.None args
        return code, output.ToString(), errors.ToString()
    }

[<Theory>]
[<InlineData("--help")>]
[<InlineData("--version")>]
let ``informational options do not execute commands`` argument =
    task {
        let executor = FakeExecutor []
        let! code, _, _ = invoke executor [| argument |]
        Assert.Equal(0, code)
        Assert.Empty executor.Calls
    }

[<Theory>]
[<InlineData("--server")>]
[<InlineData("--unknown-option")>]
let ``invalid arguments are rejected`` argument =
    task {
        let executor = FakeExecutor []
        let! code, _, _ = invoke executor [| argument |]
        Assert.NotEqual(0, code)
        Assert.Empty executor.Calls
    }

[<Fact>]
let ``local status runs only read-only nonsecret queries`` () =
    task {
        let executor = fake ()
        let! result = Status.read executor Target.Local options CancellationToken.None
        let status = unwrap result
        Assert.Equal(2, status.Length)
        let wg0 = status.Head
        Assert.Equal(UInt64.MaxValue, wg0.Peers.Head.ReceivedBytes)
        Assert.Equal(Some "[2001:db8::1]:1234", wg0.Peers.Head.Endpoint)
        Assert.Equal(Some(DateTimeOffset.FromUnixTimeSeconds 1700000000L), wg0.Peers.Head.LatestHandshake)
        Assert.Equal(None, wg0.Peers.[1].LatestHandshake)
        Assert.Equal(None, wg0.Peers.[1].Endpoint)
        Assert.Empty status.[1].Peers
        let commands = executor.Calls |> List.map (fun (command, _, _) -> command)

        Assert.Equal<Command list>(
            [
                {
                    FileName = "wg"
                    Arguments = [ "show"; "interfaces" ]
                }
                {
                    FileName = "wg"
                    Arguments = [ "show"; "all"; "endpoints" ]
                }
                {
                    FileName = "wg"
                    Arguments = [ "show"; "all"; "latest-handshakes" ]
                }
                {
                    FileName = "wg"
                    Arguments = [ "show"; "all"; "transfer" ]
                }
            ],
            commands
        )
    }

[<Fact>]
let ``empty system is a successful status`` () =
    Assert.Empty(unwrap (Status.parse "\n" "" "" ""))

[<Theory>]
[<InlineData("-1")>]
[<InlineData("NaN")>]
[<InlineData("253402300800")>]
let ``malformed handshake is not silently treated as never`` (value: string) =
    let result =
        Status.parse "wg0" $"wg0\t{keyA}\t(none)\n" $"wg0\t{keyA}\t{value}\n" $"wg0\t{keyA}\t0\t0\n"

    Assert.True(Result.isError result)

[<Fact>]
let ``parser rejects malformed counters duplicate rows and unexpected interfaces`` () =
    let endpoint = $"wg0\t{keyA}\t(none)\n"
    let handshake = $"wg0\t{keyA}\t0\n"

    for transfer in
        [
            $"wg0\t{keyA}\t-1\t0\n"
            $"wg0\t{keyA}\t18446744073709551616\t0\n"
            "garbage"
        ] do
        Assert.True(Result.isError (Status.parse "wg0" endpoint handshake transfer))

    Assert.True(Result.isError (Status.parse "wg0" (endpoint + endpoint) handshake $"wg0\t{keyA}\t0\t0\n"))
    Assert.True(Result.isError (Status.parse "wg1" endpoint handshake $"wg0\t{keyA}\t0\t0\n"))

[<Fact>]
let ``peer changes are reported instead of fabricating zero fields`` () =
    let result = Status.parse "wg0" $"wg0\t{keyA}\t(none)\n" "" $"wg0\t{keyA}\t0\t0\n"
    Assert.Equal(Error StatusError.SnapshotChanged, result)

[<Fact>]
let ``CRLF and whitespace separated interfaces are accepted`` () =
    let result =
        Status.parse "wg0\twg1\r\n" $"wg0\t{keyA}\t(none)\r\n" $"wg0\t{keyA}\t0\r\n" $"wg0\t{keyA}\t0\t0\r\n"

    Assert.Equal(2, (unwrap result).Length)

[<Theory>]
[<InlineData("status", "--local")>]
[<InlineData("--local", "status")>]
let ``global options work before and after status`` first second =
    task {
        let! code, output, errors = invoke (fake ()) [| first; second |]
        Assert.Equal(0, code)
        Assert.Contains("never", output)
        Assert.Contains("18446744073709551615", output)
        Assert.DoesNotContain("online", output)
        Assert.Equal("", errors)
    }

[<Fact>]
let ``server alias works before command and interface filter retains empty interfaces`` () =
    task {
        let executor = fake ()

        let! code, output, _ =
            invoke executor [| "--server"; "home-vps"; "status"; "--interface"; "wg1" |]

        Assert.Equal(0, code)
        Assert.Contains("Interface: wg1", output)
        Assert.DoesNotContain("Interface: wg0", output)
        Assert.Contains("No peers.", output)

        for command, _, _ in executor.Calls do
            Assert.Equal("ssh", command.FileName)
            Assert.Equal("home-vps", command.Arguments.[command.Arguments.Length - 2])
    }

[<Fact>]
let ``invalid CLI combinations do not start a process`` () =
    task {
        for args in
            [
                [| "status" |]
                [| "status"; "--local"; "--server"; "host" |]
                [| "status"; "--local"; "--ssh-config"; "config" |]
                [| "status"; "--local"; "--timeout"; "0" |]
                [| "status"; "--local"; "--timeout"; "86401" |]
                [| "status"; "--local"; "--interface"; "wg0;id" |]
            ] do
            let executor = FakeExecutor []
            let! code, _, _ = invoke executor args
            Assert.NotEqual(0, code)
            Assert.Empty executor.Calls
    }

[<Fact>]
let ``ssh command protects host options config paths and every remote word`` () =
    let payload = "a b'\";$HOME`id`$(id)\nnext"

    let command =
        Ssh.buildCommand
            {
                Destination = "user@host"
                ConfigFile = Some "C:\\SSH files\\config"
            }
            {
                FileName = "echo"
                Arguments = [ ""; payload ]
            }
        |> unwrap

    Assert.Equal("ssh", command.FileName)
    Assert.Contains("BatchMode=yes", command.Arguments)
    Assert.Contains("StrictHostKeyChecking=yes", command.Arguments)
    Assert.Contains("ClearAllForwardings=yes", command.Arguments)
    Assert.Contains("RemoteCommand=none", command.Arguments)
    Assert.Contains("C:\\SSH files\\config", command.Arguments)

    Assert.Equal<string list>(
        [ "--"; "user@host"; "'echo' '' 'a b'\"'\"'\";$HOME`id`$(id)\nnext'" ],
        command.Arguments |> List.rev |> List.take 3 |> List.rev
    )

[<Theory>]
[<InlineData("-oProxyCommand=anything")>]
[<InlineData("host;id")>]
[<InlineData("user$(id)@host")>]
[<InlineData("host\nsecond")>]
[<InlineData("host name")>]
[<InlineData("")>]
let ``unsafe SSH destinations are rejected`` destination =
    Assert.True(Result.isError (Ssh.validateDestination destination))

[<Theory>]
[<InlineData("home-vps")>]
[<InlineData("root@192.0.2.1")>]
[<InlineData("user@[2001:db8::1]")>]
let ``host aliases and IPv6 destinations are accepted`` destination =
    Assert.Equal(Ok(), Ssh.validateDestination destination)

[<Fact>]
let ``NUL is rejected at both execution boundaries`` () =
    let command =
        {
            FileName = "wg"
            Arguments = [ "a\000b" ]
        }

    Assert.True(Result.isError (Command.validate command))

    Assert.True(
        Result.isError (
            Ssh.buildCommand
                {
                    Destination = "host"
                    ConfigFile = None
                }
                command
        )
    )

[<Fact>]
let ``sudo is explicit noninteractive and quoted remotely`` () =
    task {
        let executor = fake ()

        let target =
            Target.Ssh
                {
                    Destination = "home-vps"
                    ConfigFile = None
                }

        let! result =
            Status.read executor target { options with UseSudo = true } CancellationToken.None

        Assert.True(Result.isOk result)
        let command, _, _ = executor.Calls.Head
        Assert.Equal("'sudo' '-n' '--' 'wg' 'show' 'interfaces'", List.last command.Arguments)
    }

[<Fact>]
let ``nonzero status stops immediately and reports sanitized stderr`` () =
    task {
        let executor =
            FakeExecutor
                [
                    Ok
                        {
                            ExitCode = 255
                            StandardOutput = "untrusted"
                            StandardError = "Permission denied\u001b[31m\n"
                        }
                ]

        let! code, output, errors = invoke executor [| "status"; "--server"; "host" |]
        Assert.Equal(1, code)
        Assert.Equal("", output)
        Assert.Contains("Permission denied", errors)
        Assert.DoesNotContain("\u001b", errors, StringComparison.Ordinal)
        Assert.Equal(1, executor.Calls.Length)
    }

[<Fact>]
let ``execution errors map to documented exit codes`` () =
    task {
        for error, expected in
            [
                ExecutionError.TimedOut, 124
                ExecutionError.Cancelled, 130
                ExecutionError.StartFailed "missing", 1
                ExecutionError.OutputLimitExceeded, 1
            ] do
            let! code, output, errors =
                invoke (FakeExecutor [ Error error ]) [| "status"; "--local" |]

            Assert.Equal(expected, code)
            Assert.Equal("", output)
            Assert.NotEqual<string>("", errors)
    }

[<Fact>]
let ``pre-cancelled status never starts a command`` () =
    task {
        use cancellation = new CancellationTokenSource()
        cancellation.Cancel()
        let executor = FakeExecutor []
        let! result = Status.read executor Target.Local options cancellation.Token
        Assert.Equal(Error(StatusError.Execution ExecutionError.Cancelled), result)
        Assert.Empty executor.Calls
    }

[<Fact>]
let ``one deadline is shared across all status queries`` () =
    task {
        let remaining = ResizeArray<TimeSpan>()
        let mutable index = 0

        let executor =
            { new ICommandExecutor with
                member _.Execute(_, timeout, token) =
                    task {
                        remaining.Add timeout
                        do! Task.Delay(30, token)
                        let text = fixture.[index]
                        index <- index + 1
                        return success text
                    }
            }

        let! result = Status.read executor Target.Local options CancellationToken.None
        Assert.True(Result.isOk result)
        Assert.Equal(4, remaining.Count)
        Assert.True(remaining.[3] < remaining.[0] - TimeSpan.FromMilliseconds 60.)
    }

// These tests launch only this test assembly's harmless process probe.
let private probe arguments =
    let host =
        (Environment.GetEnvironmentVariable "DOTNET_HOST_PATH": string | null)
        |> Option.ofObj
        |> Option.defaultValue "dotnet"

    {
        FileName = host
        Arguments = Assembly.GetExecutingAssembly().Location :: arguments
    }

let private execute command timeout token =
    (ProcessExecutor() :> ICommandExecutor).Execute(command, timeout, token)

[<Fact>]
let ``process execution preserves empty spaced quoted and Unicode arguments`` () =
    task {
        let arguments =
            [ ""; "a b"; "quote'\""; "trailing\\"; ";$(id)"; "Йокай"; "line\nnext" ]

        let! result =
            execute (probe ("echo" :: arguments)) options.Timeout CancellationToken.None

        let expected =
            arguments
            |> List.map (fun value -> Convert.ToBase64String(Text.Encoding.UTF8.GetBytes value))
            |> String.concat "\n"

        Assert.Equal(expected + "\n", (unwrap result).StandardOutput.Replace("\r\n", "\n"))
    }

[<Fact>]
let ``both pipes drain concurrently and nonzero exit code is retained`` () =
    task {
        let! result = execute (probe [ "flood" ]) options.Timeout CancellationToken.None
        let output = unwrap result
        Assert.Equal(7, output.ExitCode)
        Assert.Equal(262144, output.StandardOutput.Length)
        Assert.Equal(262144, output.StandardError.Length)
    }

[<Fact>]
let ``stdin is closed and missing executables are reported`` () =
    task {
        let! input = execute (probe [ "stdin" ]) options.Timeout CancellationToken.None
        Assert.Equal("EOF", (unwrap input).StandardOutput)

        let! missing =
            execute
                {
                    FileName = "wgctl-does-not-exist-874982"
                    Arguments = []
                }
                options.Timeout
                CancellationToken.None

        match missing with
        | Error(ExecutionError.StartFailed _) -> ()
        | value -> failwith $"Unexpected result: {value}"
    }

[<Fact>]
let ``timeout and cancellation terminate a running process promptly`` () =
    task {
        let clock = Stopwatch.StartNew()

        let! timedOut =
            execute (probe [ "sleep" ]) (TimeSpan.FromMilliseconds 150.) CancellationToken.None

        Assert.Equal(Error ExecutionError.TimedOut, timedOut)
        use cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds 150.)
        let! cancelled = execute (probe [ "sleep" ]) options.Timeout cancellation.Token
        Assert.Equal(Error ExecutionError.Cancelled, cancelled)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds 6.)
    }

[<Fact>]
let ``output limit terminates an unbounded writer`` () =
    task {
        let! result = execute (probe [ "overflow" ]) options.Timeout CancellationToken.None
        Assert.Equal(Error ExecutionError.OutputLimitExceeded, result)
    }

[<Fact>]
let ``POSIX remote quoting round trips through a real shell`` () =
    task {
        if not (OperatingSystem.IsWindows()) then
            let words = [ ""; "a b"; "'\";$HOME`id`$(id)"; "line\nnext"; "Йокай" ]
            let command = probe ("echo" :: words)

            let shellCommand =
                command.FileName :: command.Arguments
                |> List.map Ssh.quotePosix
                |> String.concat " "

            let! result =
                execute
                    {
                        FileName = "/bin/sh"
                        Arguments = [ "-c"; shellCommand ]
                    }
                    options.Timeout
                    CancellationToken.None

            let expected =
                words
                |> List.map (fun value -> Convert.ToBase64String(Text.Encoding.UTF8.GetBytes value))
                |> String.concat "\n"

            Assert.Equal(expected + "\n", (unwrap result).StandardOutput)
    }

[<Fact>]
let ``missing requested interface returns a useful error`` () =
    task {
        let! code, output, errors =
            invoke (fake ()) [| "status"; "--local"; "--interface"; "wg9" |]

        Assert.Equal(2, code)
        Assert.Equal("", output)
        Assert.Contains("was not found", errors)
    }

[<Fact>]
let ``pre-cancelled process never launches the executable`` () =
    task {
        use cancellation = new CancellationTokenSource()
        cancellation.Cancel()

        let! result =
            execute
                {
                    FileName = "wgctl-does-not-exist-874982"
                    Arguments = []
                }
                options.Timeout
                cancellation.Token

        Assert.Equal(Error ExecutionError.Cancelled, result)
    }

[<Fact>]
let ``invalid process timeouts fail without execution`` () =
    task {
        for timeout in [ TimeSpan.Zero; TimeSpan.FromSeconds -1.; TimeSpan.FromDays 2. ] do
            let! result = execute (probe [ "sleep" ]) timeout CancellationToken.None

            match result with
            | Error(ExecutionError.InvalidCommand _) -> ()
            | value -> failwith $"Unexpected result: {value}"
    }

[<Fact>]
let ``status cancellation between queries does not launch the next command`` () =
    task {
        use cancellation = new CancellationTokenSource()
        let mutable calls = 0

        let executor =
            { new ICommandExecutor with
                member _.Execute(_, _, _) =
                    calls <- calls + 1
                    cancellation.Cancel()
                    Task.FromResult(success "wg0")
            }

        let! result = Status.read executor Target.Local options cancellation.Token
        Assert.Equal(Error(StatusError.Execution ExecutionError.Cancelled), result)
        Assert.Equal(1, calls)
    }

[<Fact>]
let ``deadline also bounds pipes retained after the parent exits`` () =
    task {
        let clock = Stopwatch.StartNew()
        // The helper exits, leaving an inherited output pipe open for 3 seconds.
        let! result =
            execute (probe [ "orphan-pipe" ]) (TimeSpan.FromMilliseconds 500.) CancellationToken.None

        Assert.Equal(Error ExecutionError.TimedOut, result)
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds 2.5)
    }

[<Fact>]
let ``cancelling a running process kills its attached child tree`` () =
    task {
        let path = Path.Combine(Path.GetTempPath(), $"wgctl-process-{Guid.NewGuid():N}.txt")
        use cancellation = new CancellationTokenSource()
        let running = execute (probe [ "tree"; path ]) options.Timeout cancellation.Token
        let mutable pids: int array = [||]

        let alive pid =
            try
                use child = Process.GetProcessById pid
                not child.HasExited
            with :? ArgumentException ->
                false

        try
            let clock = Stopwatch.StartNew()

            while not (File.Exists path)
                  && not running.IsCompleted
                  && clock.Elapsed < TimeSpan.FromSeconds 5. do
                do! Task.Delay 20

            Assert.True(File.Exists path, "The process probe did not become ready.")
            pids <- File.ReadAllText(path).Split(',') |> Array.map int
            cancellation.Cancel()
            let! result = running
            Assert.Equal(Error ExecutionError.Cancelled, result)
            let cleanup = Stopwatch.StartNew()

            while pids |> Array.exists alive && cleanup.Elapsed < TimeSpan.FromSeconds 2. do
                do! Task.Delay 20

            for pid in pids do
                Assert.False(alive pid, $"Process {pid} survived cancellation.")
        finally
            cancellation.Cancel()

            for pid in pids do
                try
                    use child = Process.GetProcessById pid

                    if not child.HasExited then
                        child.Kill(true)
                with :? ArgumentException ->
                    ()

            if File.Exists path then
                File.Delete path
    }
