using System.Text.Json;
using System.Text.Json.Serialization;
using Momoko.Launcher.App;
using Momoko.Launcher.Games;
using Momoko.Launcher.Hooks;
using Momoko.Launcher.Services;

namespace Momoko.Launcher.Core;

// Source-generated JSON metadata for every serialized type, so the user build
// needs no reflection under NativeAOT.
[JsonSourceGenerationOptions(PropertyNamingPolicy=JsonKnownNamingPolicy.CamelCase,
    NumberHandling=JsonNumberHandling.AllowReadingFromString,
    DefaultIgnoreCondition=JsonIgnoreCondition.Never,
    WriteIndented=true)]
[JsonSerializable(typeof(LauncherSettings))]
[JsonSerializable(typeof(SessionMarker))]
[JsonSerializable(typeof(ProxyRecord))]
[JsonSerializable(typeof(ImportInfo))]
[JsonSerializable(typeof(GameDescription))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoTokens>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoClientAuthorization>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoMe>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoLaunchServers>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoTicket>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoLaunchHook>))]
[JsonSerializable(typeof(MomokoEnvelope<MomokoLaunchHookKey>))]
[JsonSerializable(typeof(MomokoEnvelope<JsonElement>))]
[JsonSerializable(typeof(MomokoError))]
[JsonSerializable(typeof(MomokoEmpty))]
[JsonSerializable(typeof(MomokoClientAuthRequest))]
[JsonSerializable(typeof(MomokoClientTokenRequest))]
[JsonSerializable(typeof(MomokoRefreshRequest))]
[JsonSerializable(typeof(MomokoLaunchHookKeyRequest))]
[JsonSerializable(typeof(SdkTicketRequest))]
#if DEV
[JsonSerializable(typeof(SdkPasswordRequest))]
#endif
[JsonSerializable(typeof(SdkErrorReply))]
[JsonSerializable(typeof(UiState))]
[JsonSerializable(typeof(UiLog))]
[JsonSerializable(typeof(UiToast))]
[JsonSerializable(typeof(UiSignal))]
internal sealed partial class LauncherJson:JsonSerializerContext;
