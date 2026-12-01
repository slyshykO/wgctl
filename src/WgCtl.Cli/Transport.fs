namespace WgCtl.Transport

open System
open System.ComponentModel
open System.Diagnostics
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks

/// Arguments are individual values, never a shell command line.
type Command =
    {
        FileName: string
        Arguments: string list
    }

type CommandOutput =
    {
        ExitCode: int
        StandardOutput: string
        StandardError: string
    }

[<RequireQualifiedAccess>]
type ExecutionError =
    | InvalidCommand of string
    | StartFailed of string
    | IoFailed of string
    | TimedOut
    | Cancelled
    | OutputLimitExceeded

/// Nonzero exit codes are successful executions, interpreted by the caller.
type ICommandExecutor =
    abstract Execute: Command * TimeSpan * CancellationToken -> Task<Result<CommandOutput, ExecutionError>>

module Command =
    let validate command =
        if String.IsNullOrWhiteSpace command.FileName || command.FileName.Contains '\000' then
            Error "The executable must be nonempty and contain no NUL character."
        elif
            command.Arguments
            |> List.exists (fun argument -> isNull (argument: string | null) || argument.Contains '\000')
        then
            Error "Arguments must not be null or contain a NUL character."
        else
            Ok()

module private ProcessLifetime =
    let stop (child: Process) =
        task {
            // Kill is best effort: a process may have exited between the check and Kill.
            // This cannot guarantee termination of detached descendants or remote jobs.
            try
                if not child.HasExited then
                    child.Kill(entireProcessTree = true)
            with
            | :? InvalidOperationException -> ()
            | :? Win32Exception -> ()
            | :? NotSupportedException ->
                try
                    child.Kill()
                with
                | :? InvalidOperationException -> ()
                | :? Win32Exception -> ()

            try
                use cleanup = new CancellationTokenSource(TimeSpan.FromSeconds 2.)
                do! child.WaitForExitAsync(cleanup.Token)
            with
            | :? OperationCanceledException -> ()
            | :? InvalidOperationException -> ()
        }

/// Uses no local shell on either Windows or Linux. Each stream is bounded to 4 million
/// UTF-16 characters; cancellation covers both execution and pipe draining.
type ProcessExecutor() =
    interface ICommandExecutor with
        member _.Execute(command, timeout, cancellationToken) =
            task {
                match Command.validate command with
                | Error message -> return Error(ExecutionError.InvalidCommand message)
                | Ok() when timeout <= TimeSpan.Zero || timeout > TimeSpan.FromDays 1. ->
                    return Error(ExecutionError.InvalidCommand "Timeout must be greater than zero and at most one day.")
                | Ok() when cancellationToken.IsCancellationRequested -> return Error ExecutionError.Cancelled
                | Ok() ->
                    use deadline = new CancellationTokenSource(timeout)

                    use lifetime =
                        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token)

                    use child = new Process()
                    let info = ProcessStartInfo(command.FileName)
                    info.UseShellExecute <- false
                    info.CreateNoWindow <- true
                    info.RedirectStandardInput <- true
                    info.RedirectStandardOutput <- true
                    info.RedirectStandardError <- true
                    info.StandardOutputEncoding <- Encoding.UTF8
                    info.StandardErrorEncoding <- Encoding.UTF8

                    for argument in command.Arguments do
                        info.ArgumentList.Add argument

                    child.StartInfo <- info
                    let mutable outputExceeded = 0

                    let capture (reader: StreamReader) =
                        task {
                            let buffer = Array.zeroCreate<char> 4096
                            let text = StringBuilder()
                            let mutable reading = true

                            try
                                while reading do
                                    let! count = reader.ReadAsync(buffer.AsMemory(), lifetime.Token)

                                    if count = 0 then
                                        reading <- false
                                    elif text.Length + count > 4 * 1024 * 1024 then
                                        Interlocked.Exchange(&outputExceeded, 1) |> ignore
                                        lifetime.Cancel()
                                        reading <- false
                                    else
                                        text.Append(buffer, 0, count) |> ignore
                            with :? OperationCanceledException ->
                                ()

                            return text.ToString()
                        }

                    let mutable started = false

                    try
                        lifetime.Token.ThrowIfCancellationRequested()
                        started <- child.Start()

                        if not started then
                            return Error(ExecutionError.StartFailed "The process did not start.")
                        else
                            // No prompts or inherited terminal input. SSH authentication uses keys/agent.
                            child.StandardInput.Close()
                            let stdout = capture child.StandardOutput
                            let stderr = capture child.StandardError
                            let finished = child.WaitForExitAsync(lifetime.Token)
                            let all = Task.WhenAll [| stdout :> Task; stderr :> Task; finished |]

                            try
                                // A descendant can retain a pipe after the main process has exited.
                                do! all.WaitAsync(lifetime.Token)
                                lifetime.Token.ThrowIfCancellationRequested()

                                return
                                    Ok
                                        {
                                            ExitCode = child.ExitCode
                                            StandardOutput = stdout.Result
                                            StandardError = stderr.Result
                                        }
                            finally
                                // Observe a late pipe error even if WaitAsync has already been cancelled.
                                all.ContinueWith(
                                    (fun (result: Task) -> result.Exception |> ignore),
                                    CancellationToken.None,
                                    TaskContinuationOptions.OnlyOnFaulted,
                                    TaskScheduler.Default
                                )
                                |> ignore
                    with
                    | :? OperationCanceledException ->
                        lifetime.Cancel()

                        if started then
                            do! ProcessLifetime.stop child

                        if cancellationToken.IsCancellationRequested then
                            return Error ExecutionError.Cancelled
                        elif Volatile.Read(&outputExceeded) <> 0 then
                            return Error ExecutionError.OutputLimitExceeded
                        else
                            return Error ExecutionError.TimedOut
                    | :? Win32Exception as error ->
                        lifetime.Cancel()

                        if started then
                            do! ProcessLifetime.stop child

                        return Error(ExecutionError.StartFailed error.Message)
                    | :? IOException as error ->
                        lifetime.Cancel()

                        if started then
                            do! ProcessLifetime.stop child

                        return Error(ExecutionError.IoFailed error.Message)
                    | :? InvalidOperationException as error ->
                        lifetime.Cancel()

                        if started then
                            do! ProcessLifetime.stop child

                        return Error(ExecutionError.StartFailed error.Message)
            }

type SshOptions =
    {
        Destination: string
        ConfigFile: string option
    }

[<RequireQualifiedAccess>]
type Target =
    | Local
    | Ssh of SshOptions

module Ssh =
    let validateDestination (destination: string) =
        // Besides option injection, disallow shell metacharacters that could reach
        // a user-configured ProxyCommand through OpenSSH's %h/%r substitution.
        if String.IsNullOrWhiteSpace destination || destination.StartsWith '-' then
            Error "Specify an SSH host alias or [user@]host, not an option."
        elif
            destination
            |> Seq.exists (fun c -> not (Char.IsAsciiLetterOrDigit c || "._-@:[]".Contains c))
        then
            Error "SSH targets may contain only ASCII letters, digits, '.', '_', '-', '@', ':', '[' and ']'."
        else
            Ok()

    /// OpenSSH joins remote arguments into a shell command. ArgumentList alone
    /// is NOT sufficient: quote every word for the Linux server's POSIX shell.
    let quotePosix (word: string) =
        if isNull (word: string | null) || word.Contains '\000' then
            invalidArg (nameof word) "A shell word cannot be null or contain NUL."

        "'" + word.Replace("'", "'\"'\"'") + "'"

    let buildCommand options command =
        match validateDestination options.Destination, Command.validate command with
        | Error message, _
        | _, Error message -> Error(ExecutionError.InvalidCommand message)
        | Ok(), Ok() ->
            match options.ConfigFile with
            | Some path when String.IsNullOrWhiteSpace path || path.Contains '\000' ->
                Error(ExecutionError.InvalidCommand "The SSH config path must be nonempty and contain no NUL.")
            | _ ->
                let remote =
                    command.FileName :: command.Arguments
                    |> List.map quotePosix
                    |> String.concat " "

                let config =
                    options.ConfigFile
                    |> Option.map (fun path -> [ "-F"; path ])
                    |> Option.defaultValue []

                Ok
                    {
                        FileName = "ssh"
                        Arguments =
                            [
                                "-T"
                                "-n"
                                "-o"
                                "BatchMode=yes"
                                "-o"
                                "StrictHostKeyChecking=yes"
                                "-o"
                                "ClearAllForwardings=yes"
                                "-o"
                                "PermitLocalCommand=no"
                                "-o"
                                "RemoteCommand=none"
                                "-o"
                                "SessionType=default"
                                "-o"
                                "ForkAfterAuthentication=no"
                                "-o"
                                "ControlMaster=no"
                                "-o"
                                "ControlPersist=no"
                            ]
                            @ config
                            @ [ "--"; options.Destination; remote ]
                    }

module Transport =
    let execute (executor: ICommandExecutor) target command timeout cancellationToken =
        let prepared =
            match target with
            | Target.Local ->
                Command.validate command
                |> Result.map (fun () -> command)
                |> Result.mapError ExecutionError.InvalidCommand
            | Target.Ssh options -> Ssh.buildCommand options command

        match prepared with
        | Error error -> Task.FromResult(Error error)
        | Ok value -> executor.Execute(value, timeout, cancellationToken)
