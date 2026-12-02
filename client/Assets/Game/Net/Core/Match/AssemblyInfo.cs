using System.Runtime.CompilerServices;

// ProtoWriter et ProtoReader restent internes : seuls les tests les appellent directement.
// Game.Net.Tests.EditMode : Test Runner de Unity ; Game.Net.Pure.Tests : tools/net-pure-tests/.
[assembly: InternalsVisibleTo("Game.Net.Tests.EditMode")]
[assembly: InternalsVisibleTo("Game.Net.Pure.Tests")]
