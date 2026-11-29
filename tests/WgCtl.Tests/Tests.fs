module WgCtl.Tests.CliTests

open WgCtl.Cli
open Xunit

[<Theory>]
[<InlineData("--help")>]
[<InlineData("--version")>]
let ``informational options succeed`` (argument: string) =
    Assert.Equal(0, Program.main [| argument |])

[<Theory>]
[<InlineData("--server")>]
[<InlineData("--unknown-option")>]
let ``invalid arguments are rejected`` (argument: string) =
    Assert.NotEqual(0, Program.main [| argument |])
