using System.Text.Json.Serialization;
using Armchro.Core.Profiles;
using Armchro.Core.Sessions;
using Armchro.Core.Themes;

namespace Armchro.Core.Settings;

/// <summary>
/// JSON metadata generated at build time for the files Armchro reads and writes (0.4.1). Measured in 0.4.0: before
/// the window appeared, the interface thread compiled 864 methods for System.Text.Json's reflection-based metadata
/// (121 ms of run-time compilation: generic converters and emitted property accessors for these types), on every
/// start. Generated code is precompiled with the rest of Armchro.Core instead.
/// <para>
/// Used only as the first metadata resolver of <see cref="JsonStore.Options"/>; the options themselves (camel case,
/// enums as strings, comments, trailing commas, named floating-point literals) are unchanged, so every file is read and
/// written exactly as before (checked by tests against the reflection resolver). Other types still use reflection.
/// </para>
/// </summary>
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(BrowserSettings))]
[JsonSerializable(typeof(ProfileStore))]
[JsonSerializable(typeof(SessionState))]
[JsonSerializable(typeof(Theme))]
[JsonSerializable(typeof(BackupManifest))]
internal sealed partial class StoredJsonContext : JsonSerializerContext;
