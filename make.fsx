// Adapted from test-arm-aot. See build/LICENSE.test-arm-aot.
module IsMain =
    open System
    open System.IO

    let fullPath (path: string) =
        try
            Path.GetFullPath path
        with _ ->
            $"Invalid path: {path}"

    let private comparison =
        if OperatingSystem.IsWindows() then
            StringComparison.OrdinalIgnoreCase
        else
            StringComparison.Ordinal

    // Resolve the entry path once, before this script changes its working directory.
    let private entryFile =
        let argv = fsi.CommandLineArgs

        if argv.Length > 0 then fullPath argv.[0] else ""

    let isEntryScript thisFile =
        not (String.IsNullOrWhiteSpace thisFile)
        && not (String.IsNullOrWhiteSpace entryFile)
        && String.Equals(thisFile, entryFile, comparison)

[<Literal>]
let rootDir = __SOURCE_DIRECTORY__

module Args =

    open System

    let private rawArgs () =
        let argv = fsi.CommandLineArgs
        if argv.Length > 1 then argv.[1..] else [||]

    let args () =
        rawArgs () |> Array.takeWhile (fun arg -> arg <> "--")

    let appArgs () =
        let args = rawArgs ()

        match args |> Array.tryFindIndex (fun arg -> arg = "--") with
        | Some index -> args.[index + 1 ..]
        | None -> [||]

    let subcommand () =
        let args = args ()

        if args.Length > 0 then
            if
                args.[0].StartsWith("--", StringComparison.OrdinalIgnoreCase)
                || args.[0].StartsWith("-", StringComparison.OrdinalIgnoreCase)
            then
                None
            else
                Some args.[0]
        else
            None

    let argsWithoutSubcommand () =
        let args = args ()

        if args.Length > 0 then
            match subcommand () with
            | Some _ -> args.[1..]
            | None -> args
        else
            [||]

    let containsArg (arg: string seq) =
        let args = argsWithoutSubcommand ()

        arg
        |> Seq.exists (fun candidate ->
            args
            |> Array.exists (fun a -> String.Equals(a, candidate, StringComparison.OrdinalIgnoreCase)))

    let getArgValue (arg: string seq) =
        let args = argsWithoutSubcommand ()

        arg
        |> Seq.tryPick (fun candidate ->
            args
            |> Array.tryFindIndex (fun a ->
                String.Equals(a, candidate, StringComparison.OrdinalIgnoreCase)
                || a.StartsWith(candidate + ":", StringComparison.OrdinalIgnoreCase))
            |> Option.bind (fun index ->
                // F# Interactive normalizes options such as "-r value" to "-r:value".
                if args.[index].StartsWith(candidate + ":", StringComparison.OrdinalIgnoreCase) then
                    Some(args.[index].Substring(candidate.Length + 1))
                elif index + 1 < args.Length then
                    Some args.[index + 1]
                else
                    None))

    let hasSubcommand (sub: string) =
        match subcommand () with
        | Some s when String.Equals(s, sub, StringComparison.OrdinalIgnoreCase) -> true
        | _ -> false

    let helpRequested () =
        args ()
        |> Array.exists (function
            | "-h"
            | "--help" -> true
            | _ -> false)

module ToolDiscovery =
    open System
    open System.Collections.Generic
    open System.Diagnostics
    open System.IO
    open System.Numerics
    open System.Text.RegularExpressions

    type Tool =
        {
            Executable: string
            Version: string
        }

        member this.BinDirectory = Path.GetDirectoryName this.Executable

    let private isWindows = OperatingSystem.IsWindows()

    let private homeDir =
        Environment.GetFolderPath Environment.SpecialFolder.UserProfile

    let private pathComparer =
        if isWindows then
            StringComparer.OrdinalIgnoreCase
        else
            StringComparer.Ordinal

    let searchDirectories () =
        [
            if not (String.IsNullOrWhiteSpace homeDir) then
                Path.Combine(homeDir, "bin")
                Path.Combine(homeDir, "bin", "_compilers")
                Path.Combine(homeDir, "bin", "compilers")
            if isWindows then
                "D:/bin/_compilers"
            "/opt"
        ]

    let private executableName name =
        if isWindows then name + ".exe" else name

    let private normalizePath (path: string) =
        let path = path.Trim().Trim('"')

        let path =
            if path.StartsWith("~/") || path.StartsWith("~\\") then
                Path.Combine(homeDir, path.Substring 2)
            else
                path

        Path.GetFullPath path

    let private versionPattern =
        @"\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?"

    // Ignore build metadata; compare numeric prerelease identifiers numerically.
    // A release sorts after prereleases with the same major/minor/patch version.
    let private versionKey (version: string) =
        let parts = version.Split('+').[0].Split([| '-' |], 2)

        let prerelease =
            if parts.Length = 1 then
                []
            else
                parts.[1].Split('.')
                |> Array.map (fun part ->
                    match BigInteger.TryParse part with
                    | true, number -> Choice1Of2 number
                    | _ -> Choice2Of2 part)
                |> Array.toList

        Version.Parse parts.[0], parts.Length = 1, prerelease

    let private tryProbe name path =
        try
            if String.IsNullOrWhiteSpace path then
                None
            else
                let path = normalizePath path

                if not (File.Exists path) then
                    None
                else
                    let startInfo =
                        ProcessStartInfo(
                            FileName = path,
                            Arguments = (if name = "zig" then "version" else "--version"),
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        )

                    use child = new Process(StartInfo = startInfo)

                    if not (child.Start()) then
                        None
                    else
                        let stdout = child.StandardOutput.ReadToEndAsync()
                        let stderr = child.StandardError.ReadToEndAsync()

                        if not (child.WaitForExit 5000) then
                            child.Kill(true)
                            None
                        else
                            let output = stdout.GetAwaiter().GetResult()
                            let errors = stderr.GetAwaiter().GetResult()

                            let pattern =
                                if name = "zig" then
                                    "^\\s*(" + versionPattern + ")\\s*$"
                                else
                                    @"\bLLVM version\s+(" + versionPattern + ")"

                            let result = Regex.Match(output + "\n" + errors, pattern, RegexOptions.IgnoreCase)

                            if child.ExitCode = 0 && result.Success then
                                let tool =
                                    {
                                        Executable = path
                                        Version = result.Groups.[1].Value
                                    }
                                // Reject version strings we cannot order.
                                versionKey tool.Version |> ignore
                                Some tool
                            else
                                None
        with _ ->
            None

    // Follow installation links, but visit their real directories only once to
    // avoid cycles and rescanning overlapping roots such as ~/bin/_compilers.
    let private installationDirectories roots =
        let visited = HashSet<string>(pathComparer)

        let rec scan path =
            seq {
                let directory =
                    try
                        let info = DirectoryInfo(normalizePath path)

                        if not info.Exists then
                            None
                        elif info.Attributes.HasFlag FileAttributes.ReparsePoint then
                            let target = info.ResolveLinkTarget(true)
                            if isNull target then None else Some target.FullName
                        else
                            Some info.FullName
                    with _ ->
                        None

                match directory with
                | Some directory when visited.Add directory ->
                    yield directory

                    let children =
                        try
                            Directory.GetDirectories directory
                        with
                        | :? IOException -> [||]
                        | :? UnauthorizedAccessException -> [||]

                    for child in Array.sort children do
                        yield! scan child
                | _ -> ()
            }

        roots |> Seq.collect scan

    let private pathDirectories () =
        match Environment.GetEnvironmentVariable "PATH" with
        | null -> Seq.empty
        | value ->
            value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            |> Seq.choose (fun path ->
                try
                    if String.IsNullOrWhiteSpace path then
                        None
                    else
                        Some(normalizePath path)
                with _ ->
                    None)

    let private executablePaths name directory =
        seq {
            yield Path.Combine(directory, executableName name)

            if name = "llvm-objcopy" then
                let versioned =
                    try
                        Directory.GetFiles(directory, "llvm-objcopy-*")
                    with
                    | :? IOException -> [||]
                    | :? UnauthorizedAccessException -> [||]

                let pattern =
                    if isWindows then
                        @"^llvm-objcopy-[0-9]+\.exe$"
                    else
                        @"^llvm-objcopy-[0-9]+$"

                let options =
                    if isWindows then
                        RegexOptions.IgnoreCase
                    else
                        RegexOptions.None

                yield!
                    versioned
                    |> Array.filter (fun path -> Regex.IsMatch(Path.GetFileName path, pattern, options))
                    |> Array.sort
        }

    let private newestIn name directories =
        let seen = HashSet<string>(pathComparer)

        directories
        |> Seq.collect (executablePaths name)
        |> Seq.filter seen.Add
        |> Seq.choose (tryProbe name)
        |> Seq.fold
            (fun best candidate ->
                match best with
                | Some current when versionKey current.Version >= versionKey candidate.Version -> best
                | _ -> Some candidate)
            None

    let private findInstalled name =
        match searchDirectories () |> installationDirectories |> newestIn name with
        | Some tool -> Some tool
        // PATH is a fallback; inspect its entries directly, without recursion.
        | None -> pathDirectories () |> newestIn name

    let findZig () =
        match Environment.GetEnvironmentVariable "ZIG_BIN" |> tryProbe "zig" with
        | Some tool -> Some tool
        | None -> findInstalled "zig"

    let findLlvmObjcopy () = findInstalled "llvm-objcopy"

    let printTools () =
        for name, findTool in [ "Zig", findZig; "llvm-objcopy", findLlvmObjcopy ] do
            match findTool () with
            | Some tool -> Console.WriteLine($"{name} {tool.Version}: {tool.Executable}")
            | None ->
                Console.Error.WriteLine($"{name} not found in the compiler directories or PATH.")
                Environment.ExitCode <- 1

module RunCmd =
    open System
    open System.Diagnostics


    [<Literal>]
    let processTimeoutMs = 600000

    let isWindows =
        let pID = Environment.OSVersion.Platform
        pID = PlatformID.Win32NT || pID = PlatformID.Win32Windows

    let isUnix =
        let pID = Environment.OSVersion.Platform
        pID = PlatformID.Unix

    let shell () =
        if isWindows then "cmd.exe" else "/bin/sh"

    let shellCmdArg () = if isWindows then "/C" else "-c"

    let run removePathsWithSpaces (exe: string) (runArgs: string seq) (extraEnvVars: (string * string) seq option) =

        let startInfo = ProcessStartInfo(exe, runArgs)

        let origPath =
            Environment.GetEnvironmentVariable "PATH"
            |> Option.ofObj
            |> Option.defaultValue ""

        let envPathSep = if isWindows then ";" else ":"

        let pathEntries (value: string) =
            value.Split(envPathSep, StringSplitOptions.RemoveEmptyEntries)
            |> Seq.filter (fun p ->
                not (String.IsNullOrWhiteSpace p)
                && (not removePathsWithSpaces || not (p.Contains ' ')))

        let clearPath = pathEntries origPath |> String.concat envPathSep

        startInfo.UseShellExecute <- false
        startInfo.CreateNoWindow <- true
        startInfo.WorkingDirectory <- rootDir
        // Native publishing keeps the host's PATH, including Visual Studio paths with spaces.
        if removePathsWithSpaces then
            startInfo.Environment.["PATH"] <- clearPath

        let nameComparison =
            if isWindows then
                StringComparison.OrdinalIgnoreCase
            else
                StringComparison.Ordinal

        for name, value in extraEnvVars |> Option.defaultValue Seq.empty do
            if String.Equals(name, "PATH", nameComparison) then
                startInfo.Environment.["PATH"] <-
                    Seq.append (pathEntries value) (pathEntries startInfo.Environment.["PATH"])
                    |> String.concat envPathSep
            else
                startInfo.Environment.[name] <- value

        use child = new Process(StartInfo = startInfo)

        if not (child.Start()) then
            failwith $"Failed to start process: {exe}"


        if not (child.WaitForExit processTimeoutMs) then
            child.Kill(true)
            failwith $"Process timed out: {exe}"

        if child.ExitCode <> 0 then
            failwith $"Process exited with code {child.ExitCode}: {exe}"

module Run =
    let run () =
        let configuration =
            if Args.containsArg [ "--release" ] then
                "Release"
            else
                "Debug"

        RunCmd.run
            false
            "dotnet"
            [
                "run"
                "--project"
                System.IO.Path.Combine(rootDir, "src", "WgCtl.Cli", "WgCtl.Cli.fsproj")
                "--configuration"
                configuration
                "--"
                yield! Args.appArgs ()
            ]
            None

module Build =
    open System
    open System.Runtime.InteropServices

    let private supportedRuntimes =
        [
            "win-x64"
            "linux-x64"
            "linux-arm"
            "linux-arm64"
            "linux-musl-x64"
            "linux-musl-arm"
            "linux-musl-arm64"
        ]

    let private nativeRuntime () =
        if RuntimeInformation.OSArchitecture <> Architecture.X64 then
            None
        elif OperatingSystem.IsWindows() then
            Some "win-x64"
        elif OperatingSystem.IsLinux() then
            Some "linux-x64"
        else
            None

    let private outputDirectory runtime =
        IO.Path.Combine(rootDir, "artifacts", runtime)

    let private publishArguments runtime =
        [
            "publish"
            IO.Path.Combine(rootDir, "src", "WgCtl.Cli", "WgCtl.Cli.fsproj")
            "-c"
            "Release"
            "-r"
            runtime
            "--artifacts-path"
            // Keep host-specific NuGet paths out of the editor's obj directory.
            IO.Path.Combine(rootDir, "artifacts", "build", RuntimeInformation.RuntimeIdentifier, runtime)
            "--output"
            outputDirectory runtime
        ]

    let private reportExecutable runtime =
        let fileName = if runtime = "win-x64" then "wgctl.exe" else "wgctl"
        let executablePath = IO.Path.Combine(outputDirectory runtime, fileName)
        Console.WriteLine($"Published executable: {executablePath}")

    let private buildNative runtime =
        Console.WriteLine($"Publishing wgctl for {runtime} with the host's native toolchain...")
        RunCmd.run false "dotnet" (publishArguments runtime @ [ "-p:PublishAotCross=false" ]) None
        reportExecutable runtime

    let private buildCross runtime =
        if not (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()) then
            failwith "Cross-compilation requires a Windows or Linux build host."

        let zig =
            match ToolDiscovery.findZig () with
            | Some tool -> tool
            | None -> failwith "Zig not found. Install Zig or set the ZIG_BIN environment variable."

        let llvmObjcopy =
            match ToolDiscovery.findLlvmObjcopy () with
            | Some tool -> tool
            | None -> failwith "llvm-objcopy not found. Install LLVM or ensure it is on PATH."

        let extraPath =
            zig.BinDirectory + string IO.Path.PathSeparator + llvmObjcopy.BinDirectory
        // Native AOT probes ObjCopyName with `where /Q` on Windows, which
        // rejects drive-qualified paths. Its directory is already on PATH.
        // Keep the full path on Unix, where `command -v` accepts it.
        let objCopyName =
            if OperatingSystem.IsWindows() then
                IO.Path.GetFileName llvmObjcopy.Executable
            else
                llvmObjcopy.Executable

        Console.WriteLine($"Building wgctl for {runtime}...")
        Console.WriteLine($"Zig {zig.Version}: {zig.Executable}")
        Console.WriteLine($"llvm-objcopy {llvmObjcopy.Version}: {llvmObjcopy.Executable}")

        RunCmd.run
            true
            "dotnet"
            [
                yield! publishArguments runtime
                "-p:PublishAot=True"
                "-p:PublishAotCross=true"
                "-p:PublishTrimmed=True"
                "-p:PublishSingleFile=True"
                "-p:InvariantGlobalization=True"
                "-p:SatelliteResourceLanguages=en"
                "-p:OptimizationPreference=Size"
                "-p:ObjCopyName=" + objCopyName
            ]
            (Some [ ("PATH", extraPath); ("ZIG_BIN", zig.Executable) ])

        reportExecutable runtime

    let private buildLocal requestedRuntime =
        let hostRuntime = nativeRuntime ()

        let runtime =
            match requestedRuntime, hostRuntime with
            | Some runtime, _ -> runtime
            | None, Some runtime -> runtime
            | None, None ->
                failwith
                    "Native publishing requires Windows x64 or Linux x64. Use -r to select a Linux cross-compilation target."

        if Some runtime = hostRuntime then
            buildNative runtime
        elif runtime = "win-x64" then
            failwith "Publishing win-x64 requires a Windows x64 host."
        else
            buildCross runtime

    let build () =
        let runtimeAliases = [ "-r"; "--runtime" ]

        let requestedRuntime =
            match Args.getArgValue runtimeAliases with
            | Some value when not (String.IsNullOrWhiteSpace value) && not (value.StartsWith "-") -> Some value
            | None when not (Args.containsArg runtimeAliases) -> None
            | _ -> failwith "Option -r/--runtime requires a runtime identifier, for example linux-arm64."

        match requestedRuntime with
        | Some runtime when not (List.contains runtime supportedRuntimes) ->
            let supported = String.concat ", " supportedRuntimes
            failwith $"Unsupported runtime '{runtime}'. Supported runtimes: {supported}."
        | _ -> ()

        let wslDistribution =
            match Args.getArgValue [ "--wsl" ] with
            | Some value when not (String.IsNullOrWhiteSpace value) && not (value.StartsWith "-") -> Some value
            | None when not (Args.containsArg [ "--wsl" ]) -> None
            | _ -> failwith "Option --wsl requires a WSL distribution name, for example Ubuntu."

        match wslDistribution with
        | None -> buildLocal requestedRuntime
        | Some _ when not (OperatingSystem.IsWindows()) ->
            failwith "Option --wsl is only supported when launching the build from Windows."
        | Some _ when requestedRuntime = Some "win-x64" ->
            failwith "Publishing win-x64 requires a Windows x64 host; omit --wsl."
        | Some distribution ->
            Console.WriteLine($"Building in WSL distribution {distribution}...")
            // WSL accepts an absolute Windows path for --cd and translates it.
            // Let the distribution choose its native default when no RID was supplied.
            RunCmd.run
                false
                "wsl.exe"
                [
                    "--distribution"
                    distribution
                    "--cd"
                    rootDir
                    "--exec"
                    "dotnet"
                    "fsi"
                    "--exec"
                    "make.fsx"
                    "--"
                    "build"
                    match requestedRuntime with
                    | Some runtime ->
                        "--runtime"
                        runtime
                    | None -> ()
                ]
                None

module Clean =
    open System
    open System.IO

    let private deleteDirectory path =
        try
            if Directory.Exists path then
                Directory.Delete(path, true)
                Console.WriteLine($"Deleted `{path}`")
        with ex ->
            Console.Error.WriteLine($"Failed to delete {path}: {ex.Message}")

    let clean () =
        let cliDir = Path.Combine(rootDir, "src", "WgCtl.Cli")
        deleteDirectory (Path.Combine(rootDir, "artifacts"))
        deleteDirectory (Path.Combine(cliDir, "bin"))

        // Keep NuGet's assets and generated imports in obj so Ionide can reload the project.
        let objDir = DirectoryInfo(Path.Combine(cliDir, "obj"))

        if objDir.Exists && not (objDir.Attributes.HasFlag FileAttributes.ReparsePoint) then
            Directory.GetDirectories objDir.FullName |> Array.iter deleteDirectory

let usage () =
    System.Console.WriteLine(
        """Usage:
  make.bat <subcommand> [options]
  bash ./make.sh <subcommand> [options]
  dotnet fsi --exec make.fsx -- <subcommand> [options]

Subcommands:
  tools        Find Zig and llvm-objcopy (including llvm-objcopy-XX) and print their versions and paths.
  build        Publish wgctl as a Release Native AOT executable to artifacts/<RID>/.
  run          Run wgctl through dotnet run (Debug by default).
  clean        Remove published and CLI build outputs, keeping NuGet restore files for Ionide.

Options:
  -h, --help          Show this help.
  -r, --runtime RID   Target runtime (default: win-x64 on Windows x64, linux-x64 on Linux x64).
  --wsl DISTRO        Run build in the named WSL distribution (Windows only).
  --release           Use Release configuration for run.
  -- [app arguments]  Pass remaining arguments to wgctl when using run.

Examples:
  bash ./make.sh run -- --help
  bash ./make.sh run --release -- status --server home-vps

Runtimes:
  win-x64, linux-x64, linux-arm, linux-arm64, linux-musl-x64, linux-musl-arm, linux-musl-arm64.
  Matching x64 host targets use plain dotnet publish; other Linux targets use Zig.
  With --wsl and no RID, the distribution chooses the native default.

Environment:
  ZIG_BIN      Optional path to a Zig executable; a valid binary takes priority.
"""
    )

let main () =
    if Args.helpRequested () then
        usage ()
    else
        match Args.subcommand () with
        | None -> usage ()
        | Some _ when Args.hasSubcommand "tools" -> ToolDiscovery.printTools ()
        | Some _ when Args.hasSubcommand "build" -> Build.build ()
        | Some _ when Args.hasSubcommand "run" -> Run.run ()
        | Some _ when Args.hasSubcommand "clean" -> Clean.clean ()
        | Some subcommand ->
            System.Console.Error.WriteLine $"Unknown subcommand: {subcommand}"
            System.Environment.ExitCode <- 1
            usage ()

if IsMain.isEntryScript (System.IO.Path.Combine [| __SOURCE_DIRECTORY__; __SOURCE_FILE__ |]) then
    try
        main ()
    with error ->
        System.Console.Error.WriteLine(error.Message)
        System.Environment.ExitCode <- 1

    exit System.Environment.ExitCode
