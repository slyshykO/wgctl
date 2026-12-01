namespace WgCtl.WireGuard

open System
open System.Diagnostics
open System.Globalization
open System.Threading
open WgCtl.Transport

type PeerStatus =
    {
        PublicKey: string
        Endpoint: string option
        LatestHandshake: DateTimeOffset option
        ReceivedBytes: uint64
        SentBytes: uint64
    }

type InterfaceStatus =
    { Name: string; Peers: PeerStatus list }

type StatusOptions =
    {
        Interface: string option
        UseSudo: bool
        Timeout: TimeSpan
    }

[<RequireQualifiedAccess>]
type StatusError =
    | InvalidInput of string
    | Execution of ExecutionError
    | CommandFailed of exitCode: int * standardError: string
    | InvalidOutput of string
    | SnapshotChanged

module Status =
    let validateInterface (name: string) =
        if
            String.IsNullOrWhiteSpace name
            || name.Length > 15
            || name = "all"
            || name = "interfaces"
            || name
               |> Seq.exists (fun c -> not (Char.IsAsciiLetterOrDigit c || "_.-".Contains c))
        then
            Error
                "Use a Linux interface name of 1–15 ASCII letters, digits, '_', '.' or '-' (not 'all' or 'interfaces')."
        else
            Ok()

    let private lines (text: string) =
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        |> Array.map (fun line -> line.TrimEnd '\r')

    let private publicKey (value: string) =
        try
            value.Length = 44 && (Convert.FromBase64String value).Length = 32
        with :? FormatException ->
            false

    let private rows field valueCount parseValue output =
        let folder result (line: string) =
            result
            |> Result.bind (fun entries ->
                let parts = line.Split '\t'

                if
                    parts.Length <> valueCount + 2
                    || String.IsNullOrWhiteSpace parts.[0]
                    || not (publicKey parts.[1])
                then
                    Error(StatusError.InvalidOutput $"Malformed wg show all {field} row.")
                else
                    let key = parts.[0], parts.[1]

                    if Map.containsKey key entries then
                        Error(StatusError.InvalidOutput $"Duplicate wg show all {field} row.")
                    else
                        parseValue parts.[2..]
                        |> Result.map (fun value -> Map.add key value entries)
                        |> Result.mapError (fun _ -> StatusError.InvalidOutput $"Invalid wg show all {field} value."))

        Array.fold folder (Ok Map.empty) (lines output)

    let private endpoint (values: string array) =
        match values.[0] with
        | "(none)" -> Ok None
        | value when String.IsNullOrWhiteSpace value || value |> Seq.exists Char.IsControl -> Error()
        | value -> Ok(Some value)

    let private handshake (values: string array) =
        match Int64.TryParse(values.[0], NumberStyles.None, CultureInfo.InvariantCulture) with
        | true, 0L -> Ok None
        | true, seconds ->
            try
                Ok(Some(DateTimeOffset.FromUnixTimeSeconds seconds))
            with :? ArgumentOutOfRangeException ->
                Error()
        | _ -> Error()

    let private transfer (values: string array) =
        match
            UInt64.TryParse(values.[0], NumberStyles.None, CultureInfo.InvariantCulture),
            UInt64.TryParse(values.[1], NumberStyles.None, CultureInfo.InvariantCulture)
        with
        | (true, received), (true, sent) -> Ok(received, sent)
        | _ -> Error()

    /// These queries deliberately exclude dump/showconf: those contain secrets.
    /// Separate wg reads are not atomic; reject differing peer sets rather than
    /// fabricating zero counters or a "never" handshake for a missing observation.
    let parse (interfacesOutput: string) endpointsOutput handshakesOutput transferOutput =
        let interfaces =
            interfacesOutput.Split([| ' '; '\t'; '\r'; '\n' |], StringSplitOptions.RemoveEmptyEntries)
            |> Array.toList

        if
            interfaces |> List.exists (fun name -> validateInterface name |> Result.isError)
            || (Set.ofList interfaces).Count <> interfaces.Length
        then
            Error(StatusError.InvalidOutput "Malformed wg show interfaces output.")
        else
            rows "endpoints" 1 endpoint endpointsOutput
            |> Result.bind (fun endpoints ->
                rows "latest-handshakes" 1 handshake handshakesOutput
                |> Result.bind (fun handshakes ->
                    rows "transfer" 2 transfer transferOutput
                    |> Result.bind (fun transfers ->
                        let keys values =
                            values |> Map.toSeq |> Seq.map fst |> Set.ofSeq

                        if
                            keys endpoints <> keys handshakes
                            || keys endpoints <> keys transfers
                            || endpoints |> Map.exists (fun (name, _) _ -> not (List.contains name interfaces))
                        then
                            Error StatusError.SnapshotChanged
                        else
                            interfaces
                            |> List.map (fun name ->
                                {
                                    Name = name
                                    Peers =
                                        endpoints
                                        |> Map.toList
                                        |> List.choose (fun ((interfaceName, key), value) ->
                                            if interfaceName <> name then
                                                None
                                            else
                                                let received, sent = transfers.[interfaceName, key]

                                                Some
                                                    {
                                                        PublicKey = key
                                                        Endpoint = value
                                                        LatestHandshake = handshakes.[interfaceName, key]
                                                        ReceivedBytes = received
                                                        SentBytes = sent
                                                    })
                                })
                            |> Ok)))

    let read (executor: ICommandExecutor) target options (cancellationToken: CancellationToken) =
        task {
            let validation =
                options.Interface |> Option.map validateInterface |> Option.defaultValue (Ok())

            match validation with
            | Error message -> return Error(StatusError.InvalidInput message)
            | Ok() when options.Timeout <= TimeSpan.Zero || options.Timeout > TimeSpan.FromDays 1. ->
                return Error(StatusError.InvalidInput "Timeout must be greater than zero and at most one day.")
            | Ok() ->
                let elapsed = Stopwatch.StartNew()

                let query arguments =
                    task {
                        let remaining = options.Timeout - elapsed.Elapsed

                        if cancellationToken.IsCancellationRequested then
                            return Error(StatusError.Execution ExecutionError.Cancelled)
                        elif remaining <= TimeSpan.Zero then
                            return Error(StatusError.Execution ExecutionError.TimedOut)
                        else
                            let command =
                                if options.UseSudo then
                                    {
                                        FileName = "sudo"
                                        Arguments = [ "-n"; "--"; "wg" ] @ arguments
                                    }
                                else
                                    {
                                        FileName = "wg"
                                        Arguments = arguments
                                    }

                            let! result = Transport.execute executor target command remaining cancellationToken

                            return
                                match result with
                                | Error error -> Error(StatusError.Execution error)
                                | Ok output when output.ExitCode <> 0 ->
                                    Error(StatusError.CommandFailed(output.ExitCode, output.StandardError))
                                | Ok output -> Ok output.StandardOutput
                    }

                let! interfaces = query [ "show"; "interfaces" ]

                match interfaces with
                | Error error -> return Error error
                | Ok interfaces ->
                    let! endpoints = query [ "show"; "all"; "endpoints" ]

                    match endpoints with
                    | Error error -> return Error error
                    | Ok endpoints ->
                        let! handshakes = query [ "show"; "all"; "latest-handshakes" ]

                        match handshakes with
                        | Error error -> return Error error
                        | Ok handshakes ->
                            let! transfers = query [ "show"; "all"; "transfer" ]

                            return
                                transfers
                                |> Result.bind (parse interfaces endpoints handshakes)
                                |> Result.bind (fun status ->
                                    match options.Interface with
                                    | None -> Ok status
                                    | Some name ->
                                        match status |> List.tryFind (fun item -> item.Name = name) with
                                        | Some item -> Ok [ item ]
                                        | None ->
                                            Error(
                                                StatusError.InvalidInput $"WireGuard interface '{name}' was not found."
                                            ))
        }
