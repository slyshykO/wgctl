module WgCtl.Cli.StatusCommand

open System
open System.Globalization
open System.IO
open System.Threading
open WgCtl.Transport
open WgCtl.WireGuard

/// Remove terminal control characters from external diagnostics and table cells.
let private printable (text: string) =
    text
    |> Seq.map (fun c -> if Char.IsControl c then ' ' else c)
    |> Seq.toArray
    |> String

let private render (output: TextWriter) status =
    if List.isEmpty status then
        output.WriteLine "No WireGuard interfaces found."

    for item in status do
        output.WriteLine $"Interface: {printable item.Name}"

        if List.isEmpty item.Peers then
            output.WriteLine "  No peers."
        else
            output.WriteLine
                "PUBLIC KEY                                    ENDPOINT                         LAST HANDSHAKE (UTC)      RX BYTES              TX BYTES"

            for peer in item.Peers do
                let key = (printable peer.PublicKey).PadRight 44

                let endpoint =
                    (peer.Endpoint |> Option.defaultValue "(none)" |> printable).PadRight 32

                let handshake =
                    peer.LatestHandshake
                    |> Option.map (fun time ->
                        time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                    |> Option.defaultValue "never"

                let received = peer.ReceivedBytes.ToString(CultureInfo.InvariantCulture).PadRight 21
                let sent = peer.SentBytes.ToString(CultureInfo.InvariantCulture)
                output.WriteLine $"{key}  {endpoint} {handshake.PadRight 24} {received} {sent}"

let private explain error =
    match error with
    | StatusError.InvalidInput message -> 2, message
    | StatusError.InvalidOutput message -> 1, message
    | StatusError.SnapshotChanged -> 1, "WireGuard peers changed while status was being read; retry the command."
    | StatusError.Execution ExecutionError.Cancelled -> 130, "Operation cancelled."
    | StatusError.Execution ExecutionError.TimedOut ->
        124, "Status timed out. Check SSH connectivity or increase --timeout."
    | StatusError.Execution ExecutionError.OutputLimitExceeded -> 1, "Command output exceeded the size limit."
    | StatusError.Execution(ExecutionError.InvalidCommand message) -> 2, message
    | StatusError.Execution(ExecutionError.StartFailed message) ->
        1, $"Cannot start command. Check that ssh/wg (and sudo if selected) are installed and on PATH. {message}"
    | StatusError.Execution(ExecutionError.IoFailed message) -> 1, $"Cannot read command output: {message}"
    | StatusError.CommandFailed(255, message) ->
        1, $"SSH failed. Check the host alias, known_hosts and key/agent authentication. {message}"
    | StatusError.CommandFailed(code, message) ->
        1,
        $"Command exited with code {code}. Check WireGuard installation and permissions; --sudo uses noninteractive sudo. {message}"

let run executor target options (output: TextWriter) (errorOutput: TextWriter) (cancellationToken: CancellationToken) =
    task {
        let! result = Status.read executor target options cancellationToken

        match result with
        | Ok status ->
            render output status
            return 0
        | Error error ->
            let code, message = explain error
            errorOutput.WriteLine(printable message)
            return code
    }
