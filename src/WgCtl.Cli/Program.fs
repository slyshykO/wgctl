module WgCtl.Cli.Program

open System
open System.CommandLine
open FSharp.SystemCommandLine

let private serverOption =
    Input.optionMaybe<string> "--server"
    |> Input.alias "-s"
    |> Input.desc "SSH host or connection profile for the WireGuard server."
    |> Input.editOption (fun option -> option.Arity <- ArgumentArity.ExactlyOne)
    |> Input.validate (function
        | Some server when String.IsNullOrWhiteSpace server -> Error "The server must not be empty."
        | _ -> Ok())

let private run (server: string option) =
    printn "wgctl - WireGuard management over SSH"

    match server with
    | Some value -> printn $"Server: {value}"
    | None -> ()

    printn "VPN management commands are not implemented yet."
    0

[<EntryPoint>]
let main argv =
    rootCommand argv {
        description "Manage a WireGuard VPN over SSH."
        inputs serverOption
        setAction run
    }
