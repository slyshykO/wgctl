module WgCtl.Cli.Program

open System
open System.CommandLine
open System.IO
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks
open FSharp.SystemCommandLine
open WgCtl.Transport
open WgCtl.WireGuard

/// Exposed for tests: command execution is injected, so no SSH/VPS is needed.
let mainWith
    (executor: ICommandExecutor)
    (output: TextWriter)
    (errorOutput: TextWriter)
    (cancellationToken: CancellationToken)
    argv
    =
    let serverOption =
        Input.optionMaybe<string> "--server"
        |> Input.alias "-s"
        |> Input.desc "SSH config host alias or [user@]host."
        |> Input.editOption (fun option -> option.Arity <- ArgumentArity.ExactlyOne)
        |> Input.validate (function
            | Some value -> Ssh.validateDestination value
            | None -> Ok())
        |> Input.recursive

    let localOption =
        Input.option<bool> "--local"
        |> Input.desc "Execute wg on this machine instead of using SSH."
        |> Input.recursive

    let configOption =
        Input.optionMaybe<string> "--ssh-config"
        |> Input.desc "Alternative OpenSSH configuration file (-F)."
        |> Input.editOption (fun option -> option.Arity <- ArgumentArity.ExactlyOne)
        |> Input.validate (function
            | Some value when String.IsNullOrWhiteSpace value || value.Contains '\000' ->
                Error "The SSH config path must be nonempty and contain no NUL."
            | _ -> Ok())
        |> Input.recursive

    let timeoutOption =
        Input.option<int> "--timeout"
        |> Input.def 30
        |> Input.desc "Total status deadline in seconds (1–86400; default 30)."
        |> Input.validate (fun value ->
            if value >= 1 && value <= 86400 then
                Ok()
            else
                Error "Timeout must be between 1 and 86400 seconds.")
        |> Input.recursive

    let sudoOption =
        Input.option<bool> "--sudo"
        |> Input.desc "Run wg through sudo -n (never prompt for a password)."
        |> Input.recursive

    let interfaceOption =
        Input.optionMaybe<string> "--interface"
        |> Input.alias "-i"
        |> Input.desc "Display one Linux WireGuard interface (default: all)."
        |> Input.editOption (fun option -> option.Arity <- ArgumentArity.ExactlyOne)
        |> Input.validate (function
            | Some value -> Status.validateInterface value
            | None -> Ok())

    let statusCommand =
        command "status" {
            description "Read WireGuard endpoints, last handshakes and traffic counters."
            inputs (Input.context, interfaceOption)

            setAction (fun (context, interfaceName) ->
                task {
                    let server = serverOption.GetValue context.ParseResult
                    let local = localOption.GetValue context.ParseResult
                    let config = configOption.GetValue context.ParseResult
                    let timeout = timeoutOption.GetValue context.ParseResult
                    let sudo = sudoOption.GetValue context.ParseResult

                    let target =
                        match server, local, config with
                        | Some _, true, _ -> Error "Choose either --server or --local."
                        | None, _, Some _ -> Error "--ssh-config requires --server."
                        | Some destination, false, config ->
                            Ok(
                                Target.Ssh
                                    {
                                        Destination = destination
                                        ConfigFile = config
                                    }
                            )
                        | None, true, None -> Ok Target.Local
                        | None, false, None -> Error "Specify --server <SSH host alias> or --local."

                    match target with
                    | Error message ->
                        errorOutput.WriteLine message
                        return 2
                    | Ok target ->
                        use linked =
                            CancellationTokenSource.CreateLinkedTokenSource(
                                cancellationToken,
                                context.CancellationToken
                            )

                        let options =
                            {
                                Interface = interfaceName
                                UseSudo = sudo
                                Timeout = TimeSpan.FromSeconds(float timeout)
                            }

                        return! StatusCommand.run executor target options output errorOutput linked.Token
                })
        }

    rootCommand argv {
        description "Manage a WireGuard VPN over SSH."
        addInputs [ serverOption; localOption; configOption; timeoutOption; sudoOption ]
        noActionAsync
        addCommand statusCommand
    }

[<EntryPoint>]
let main argv =
    use cancellation = new CancellationTokenSource()

    let completed =
        TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)

    let cancel () =
        try
            cancellation.Cancel()
        with :? ObjectDisposedException ->
            ()

    let onTermination (context: PosixSignalContext) =
        context.Cancel <- true
        cancel ()

        // Windows close/shutdown notifications cannot be suppressed. Allow the
        // command's bounded cleanup to finish before returning to the OS.
        if OperatingSystem.IsWindows() then
            completed.Task.Wait(TimeSpan.FromSeconds 3.) |> ignore

    use terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, onTermination)
    use hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, onTermination)

    let cancelHandler =
        ConsoleCancelEventHandler(fun _ e ->
            e.Cancel <- true
            cancel ())

    Console.CancelKeyPress.AddHandler cancelHandler

    try
        (mainWith (ProcessExecutor()) Console.Out Console.Error cancellation.Token argv).GetAwaiter().GetResult()
    finally
        completed.TrySetResult() |> ignore
        Console.CancelKeyPress.RemoveHandler cancelHandler
