using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using Archipelago.MultiClient.Net.Packets;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

public partial class ArchipelagoClientManager
{
    // Archipelago connection lifecycle.
    // Handles login, session identity validation, connection tags, and disconnect cleanup.
    public static ArchipelagoClientManager Instance;

    private ArchipelagoSession session;
    private sealed class LoginRequest
    {
        public int SaveSlot;
        public string Host, SlotName, Password;
        public int Port;
        public Task<LoginResult> Pending;
    }

    private LoginRequest login;
    private bool packetHookSubscribed = false;

    public bool IsConnected =>
        !IsConnecting && session != null &&
        LaikaMod.SessionState != null &&
        LaikaMod.SessionState.Connection != null &&
        LaikaMod.SessionState.Connection.IsConnected &&
        LaikaMod.SessionState.Connection.IsAuthenticated;

    public bool IsConnecting => login != null;

    public ArchipelagoClientManager()
    {
        Instance = this;
    }

    public void Connect(string host, int port, string slotName, string password)
    {
        if (IsConnecting || IsConnected) return;
        string problem = APConnectionHelp.Validate(host, port, slotName);
        if (problem != null)
        {
            LaikaMod.SetConnectionFeedback(problem, true);
            LaikaMod.AnnounceAPError("[AP] " + problem);
            LaikaMod.LogWarning("AP: " + problem);
            return;
        }

        var request = new LoginRequest
        {
            SaveSlot = LaikaMod.ActiveSaveSlotIndex, Host = host, Port = port,
            SlotName = slotName, Password = password
        };
        login = request;
        try
        {
            LaikaMod.SetConnectionFeedback();
            LaikaMod.LogInfo($"Connecting to Archipelago on port {port} for save {request.SaveSlot + 1}.");
            LaikaMod.AnnounceAPInfo($"[AP] Connecting to {host}:{port}...");
            packetHookSubscribed = false;
            LaikaMod.SessionState.Connection.IsConnected = false;
            LaikaMod.SessionState.Connection.IsAuthenticated = false;
            LaikaMod.RefreshDevOverlay();

            var transport = ArchipelagoSessionFactory.CreateSession(APConnectionHelp.Endpoint(host, port), port);
            session = transport;
            BeginQuestRecoveryConnection(transport);
            LoginResult SignIn() => transport.TryConnectAndLogin(
                "Laika: Aged Through Blood", slotName, ItemsHandlingFlags.AllItems,
                version: new Version(0, 6, 8),
                password: string.IsNullOrWhiteSpace(password) ? null : password,
                uuid: null, requestSlotData: true);

            // Only the blocking network call runs off-thread. Automatic sign-in
            // at save load still applies world options before gameplay starts.
            if (LaikaMod.ShowAPSettingsPopup)
                request.Pending = System.Threading.Tasks.Task.Run(SignIn);
            else
                CompleteLogin(request, SignIn());
        }
        catch (Exception ex)
        {
            FailLogin(APConnectionHelp.Explain(null, ex));
        }
    }

    // Called by Unity Update. A cancelled request is no longer reachable here.
    internal void PollConnection()
    {
        var request = login;
        if (request?.Pending != null && request.Pending.IsCompleted)
        {
            if (request.SaveSlot != LaikaMod.ActiveSaveSlotIndex || LaikaMod.SessionState?.APEnabled != true)
            {
                Disconnect("Save slot changed while connecting");
                return;
            }
            try { CompleteLogin(request, request.Pending.GetAwaiter().GetResult()); }
            catch (Exception ex) { FailLogin(APConnectionHelp.Explain(null, ex)); }
        }
        else if (request == null && IsConnected && !session.Socket.Connected)
        {
            Disconnect("Lost connection to the room");
            LaikaMod.SetConnectionFeedback("Connection lost. Check the server and click Connect to retry.", true);
            LaikaMod.RefreshTitleConnection();
        }
    }

    private void FailLogin(string message)
    {
        login = null;
        LaikaMod.SessionState.Connection.IsConnected = false;
        LaikaMod.SessionState.Connection.IsAuthenticated = false;
        TryCloseTransport();
        session = null;
        LaikaMod.LogWarning("AP: " + message);
        LaikaMod.AnnounceAPError("[AP] " + message);
        LaikaMod.SaveSessionState();
        LaikaMod.RefreshDevOverlay();
        LaikaMod.SetConnectionFeedback(message, true);
        LaikaMod.RefreshTitleConnection();
    }

    private void CompleteLogin(LoginRequest request, LoginResult loginResult)
    {
        if (!loginResult.Successful)
        {
            FailLogin(APConnectionHelp.Explain(loginResult as LoginFailure));
            return;
        }
        if (!session.Socket.Connected)
        {
            FailLogin("The server closed the connection. Check the room and try again.");
            return;
        }
        login = null;
        string host = request.Host, slotName = request.SlotName, password = request.Password;
        int port = request.Port;
        try
        {
            // Save live connection info into our local AP session state.
            LaikaMod.SessionState.Connection.Host = host;
            LaikaMod.SessionState.Connection.Port = port;
            LaikaMod.SessionState.Connection.SlotName = slotName;
            LaikaMod.SessionState.Connection.Password = password ?? "";
            LaikaMod.SessionState.Connection.IsConnected = true;
            LaikaMod.SessionState.Connection.IsAuthenticated = true;

            // Never borrow a previous login's team/slot when metadata is missing.
            LaikaMod.SessionState.Connection.Team = -1;
            LaikaMod.SessionState.Connection.Slot = 0;
            TryCaptureSlotMetadata(loginResult);
            ValidateSessionIdentityAndResetCacheIfNeeded(host, port, slotName, loginResult);
            ConfirmQuestRecoveryIdentity();
            ImportServerCheckedLocations();

            LaikaMod.SessionState.APEnabled = true;
            LaikaMod.HasReconciledReceivedItemsThisConnection = false;
            LaikaMod.SaveSessionState();
            LaikaMod.RefreshDevOverlay();

            SubscribeGameplayHooks();

            LaikaMod.ResetUniversalTrackerRegionCache("AP connected");

            TryApplyLiveSlotData(loginResult);

            try
            {
                if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().IsValid())
                {
                    LaikaMod.TryUpdateUniversalTrackerRegionFromScene(
                        UnityEngine.SceneManagement.SceneManager.GetActiveScene(),
                        "ArchipelagoClientManager.Connect.Success"
                    );
                }
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"UT MAP: failed immediate region sync after AP connect.\n{ex}");
            }

            RefreshConnectionTags();
            LaikaMod.RequestReceivedItemPump("connect");
        }
        catch (Exception ex)
        {
            LaikaMod.LogError("AP: Could not initialize this slot after login (" + ex.GetType().Name + ").");
            FailLogin("Signed in but could not load this slot. Check the mod and APWorld versions.");
            return;
        }

        LaikaMod.LogInfo("AP: Connected successfully!");
        LaikaMod.AnnounceAPSuccess("[AP] Connected to server.");
        LaikaMod.SetConnectionFeedback();
        LaikaMod.RefreshTitleConnection(true);
    }

    private void TryCaptureSlotMetadata(object loginResult)
    {
        try
        {
            // Use reflection here so we do not hard-lock ourselves to one exact library shape yet.
            var loginResultType = loginResult.GetType();

            var teamProperty = loginResultType.GetProperty("Team");
            if (teamProperty != null)
            {
                object teamValue = teamProperty.GetValue(loginResult, null);
                if (teamValue != null)
                {
                    LaikaMod.SessionState.Connection.Team = Convert.ToInt32(teamValue);
                }
            }

            var slotProperty = loginResultType.GetProperty("Slot");
            if (slotProperty != null)
            {
                object slotValue = slotProperty.GetValue(loginResult, null);
                if (slotValue != null)
                {
                    LaikaMod.SessionState.Connection.Slot = Convert.ToInt32(slotValue);
                }
            }

            LaikaMod.LogInfo(
                $"AP: Connection metadata captured. " +
                $"Team={LaikaMod.SessionState.Connection.Team}, " +
                $"Slot={LaikaMod.SessionState.Connection.Slot}"
            );
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning($"AP: Could not capture slot/team metadata:\n{ex}");
        }
    }

    // A hosted room can reopen on another port. Keep the original key intact:
    // native markers and older receipt journals embed it verbatim. An endpoint
    // suffix alone is not enough evidence to bind two saves.
    internal static bool SameSession(string left, string right)
    {
        if (string.IsNullOrEmpty(left) || string.IsNullOrEmpty(right)) return false;
        if (left == right) return true;
        int a = left.IndexOf('|'), b = right.IndexOf('|');
        if (a <= 0 || b <= 0 || left.Length - a != right.Length - b ||
            string.CompareOrdinal(left, a, right, b, left.Length - a) != 0) return false;
        int colon = left.LastIndexOf(':', a - 1);
        if (colon < 1 || right.LastIndexOf(':', b - 1) != colon ||
            string.CompareOrdinal(left, 0, right, 0, colon) != 0) return false;

        int oldPort, newPort, team, slot;
        if (!ReadIdentityNumber(left.Substring(colon + 1, a - colon - 1), out oldPort) ||
            !ReadIdentityNumber(right.Substring(colon + 1, b - colon - 1), out newPort) ||
            oldPort < 1 || oldPort > 65535 || newPort < 1 || newPort > 65535) return false;

        string[] fields = left.Substring(a + 1).Split('|');
        return fields.Length == 4 &&
            fields[0].StartsWith("slotName=", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(fields[0].Substring(9)) &&
            fields[1].StartsWith("team=", StringComparison.Ordinal) && ReadIdentityNumber(fields[1].Substring(5), out team) &&
            fields[2].StartsWith("slot=", StringComparison.Ordinal) && ReadIdentityNumber(fields[2].Substring(5), out slot) && slot > 0 &&
            fields[3].StartsWith("seed=", StringComparison.Ordinal) && IsKnownSeed(fields[3].Substring(5));
    }

    private static bool ReadIdentityNumber(string value, out int number)
    {
        return int.TryParse(value, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out number);
    }

    private static bool IsKnownSeed(string seed)
    {
        return !string.IsNullOrWhiteSpace(seed) && !string.Equals(seed.Trim(), "unknown", StringComparison.OrdinalIgnoreCase);
    }

    private void ValidateSessionIdentityAndResetCacheIfNeeded(
    string host,
    int port,
    string slotName,
    object loginResult)
    {
        try
        {
            if (LaikaMod.SessionState == null)
                return;

            if (LaikaMod.SessionState.SentLocationIds == null)
                LaikaMod.SessionState.SentLocationIds = new List<long>();

            string seedName = TryReadSeedName(loginResult);

            if (!IsKnownSeed(seedName) || LaikaMod.SessionState.Connection.Team < 0 ||
                LaikaMod.SessionState.Connection.Slot <= 0)
                throw new InvalidOperationException("Missing seed, team or slot. Reconnect before playing. Existing check and item history preserved.");

            string newIdentityKey =
                $"{host}:{port}|slotName={slotName}|team={LaikaMod.SessionState.Connection.Team}|slot={LaikaMod.SessionState.Connection.Slot}|seed={seedName}";

            string oldIdentityKey = LaikaMod.SessionState.SessionIdentityKey ?? "";

            if (string.IsNullOrWhiteSpace(oldIdentityKey))
            {
                LaikaMod.SessionState.SessionIdentityKey = newIdentityKey;
                LaikaMod.SessionState.SessionSeedName = seedName;

                LaikaMod.LogInfo("AP CACHE: first connection for this save.");
                return;
            }

            if (SameSession(oldIdentityKey, newIdentityKey))
            {
                LaikaMod.SessionState.SessionSeedName = seedName;
                LaikaMod.LogInfo("AP CACHE: " + (oldIdentityKey == newIdentityKey ? "same room." :
                    "Port changed, same host, seed, team and slot. Keeping this save and its check history.") +
                    " Received=" + LaikaMod.SessionState.LastProcessedReceivedItemIndex +
                    ", known checks=" + LaikaMod.SessionState.SentLocationIds.Count + ".");
                return;
            }

            LaikaMod.LogWarning("AP CACHE: different room or player. Resetting receipt history for this slot. " +
                "Use the matching native save for this seed.");

            LaikaMod.SessionState.SessionIdentityKey = newIdentityKey;
            LaikaMod.SessionState.SessionSeedName = seedName;

            LaikaMod.SessionState.LastProcessedReceivedItemIndex = 0;
            LaikaMod.SessionState.GoalReported = false;
            LaikaMod.SessionState.SentLocationIds.Clear();
            LaikaMod.SessionState.APUnlockedMapAreaIds = new List<string>();
            LaikaMod.SessionState.TutorialHookDebrisEventObserved = false;
            LaikaMod.SessionState.HeartglazeFlowerReceivedFromAP = false;
            LaikaMod.SessionState.HeartglazeFlowerDeferredNoticeShown = false;
            LaikaMod.WaitingToRemoveHeartglazeFlowerAfterQuestUpdate = false;
            LaikaMod.HeartglazeFlowerCleanupDone = false;
            LaikaMod.SessionState.HarpoonPiece1ReceivedFromAP = false;
            LaikaMod.SessionState.HarpoonPiece2ReceivedFromAP = false;
            LaikaMod.SessionState.HarpoonPieceDeferredDeliveryNoticeShown = false;
            LaikaMod.SessionState.HarpoonPieceDeferredNoticeShown = false;
            LaikaMod.SessionState.RadioSilenceDashBypassNoticeShown = false;

            // These histories describe what THIS AP session delivered/consumed.
            // Keeping them when the seed identity changes can falsely satisfy a
            // new goal (notably Puppy Gifts) before the new room sends anything.
            if (LaikaMod.SessionState.ReceivedAPItemKeys == null)
                LaikaMod.SessionState.ReceivedAPItemKeys = new List<string>();
            else
                LaikaMod.SessionState.ReceivedAPItemKeys.Clear();

            if (LaikaMod.SessionState.VanillaConsumedAPItemKeys == null)
                LaikaMod.SessionState.VanillaConsumedAPItemKeys = new List<string>();
            else
                LaikaMod.SessionState.VanillaConsumedAPItemKeys.Clear();

            LaikaMod.PendingItemQueue.Clear();
            LaikaMod.IsProcessingQueue = false;
            LaikaMod.ClearAPPresentationState("new AP session identity");

            LaikaMod.AnnounceAPWarning("[AP] New seed/session detected. Resetting AP cache for this save slot.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Cannot verify AP room identity. Check seed and slot before retrying.", ex);
        }
    }

    private const string SuppressPrintJsonLine = "\u0001SUPPRESS_AP_PRINTJSON_LINE";

    public void SubscribeGameplayHooks()
    {
        if (session == null)
            return;

        if (packetHookSubscribed)
        {
            LaikaMod.LogInfo("AP: PacketReceived hook already subscribed.");
            return;
        }

        try
        {
            session.Socket.PacketReceived += OnPacketReceived;
            packetHookSubscribed = true;
            LaikaMod.LogInfo("AP: PacketReceived hook subscribed.");
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning($"AP: failed to subscribe packet hook:\n{ex}");
        }
    }

    public void RefreshConnectionTags()
    {
        if (session == null || !IsConnected)
            return;

        List<string> tags = new List<string>();

        if (LaikaMod.WorldOptions.DeathLinkEnabled)
            tags.Add("DeathLink");

        try
        {
            var packet = new ConnectUpdatePacket
            {
                Tags = tags.ToArray(),
                ItemsHandling = ItemsHandlingFlags.AllItems
            };

            session.Socket.SendPacket(packet);

            LaikaMod.LogInfo("AP: refreshed connection tags -> " + string.Join(", ", tags.ToArray()));
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning("AP: failed to refresh connection tags:\n" + ex);
        }
    }

    public void Disconnect(string reason = "Manual disconnect")
    {
        var abandoned = login?.Pending;
        var transport = session;
        login = null;
        // If cancellation raced a server handshake, close only that old
        // transport when it finishes. No Unity or save access on this thread.
        if (abandoned != null && transport != null)
        {
            abandoned.ContinueWith(done =>
            {
                if (done.IsFaulted) _ = done.Exception;
                if (transport.Socket.Connected) _ = transport.Socket.DisconnectAsync();
            }, TaskScheduler.Default);
        }
        try
        {
            if (session != null && packetHookSubscribed)
            {
                session.Socket.PacketReceived -= OnPacketReceived;
                packetHookSubscribed = false;
                LaikaMod.LogInfo("AP: PacketReceived hook unsubscribed.");
            }
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning(
                $"AP: failed to unsubscribe packet hook during disconnect:\n{ex}"
            );
        }

        // Always discard DeathLinks belonging to the connection being closed,
        // even if packet-hook cleanup encountered a problem.
        LaikaMod.ClearPendingIncomingDeathLinks("AP disconnect");

        try
        {
            TryCloseTransport();

            session = null;

            if (LaikaMod.SessionState != null && LaikaMod.SessionState.Connection != null)
            {
                LaikaMod.SessionState.Connection.IsConnected = false;
                LaikaMod.SessionState.Connection.IsAuthenticated = false;
                LaikaMod.SessionState.Connection.Team = 0;
                LaikaMod.SessionState.Connection.Slot = 0;
            }

            LaikaMod.SetConnectionFeedback("Disconnected.");
            LaikaMod.SaveSessionState();
            LaikaMod.RefreshDevOverlay();

            LaikaMod.LogInfo($"AP: Disconnected. Reason={reason}");
            LaikaMod.AnnounceAPWarning($"[AP] Disconnected: {reason}");
        }
        catch (Exception ex)
        {
            LaikaMod.LogError($"AP: Disconnect failed:\n{ex}");
        }
    }

    public void SendGoalCompletionStatus(string sourceTag)
    {
        try
        {
            if (!IsConnected || session == null || session.Socket == null)
            {
                LaikaMod.LogWarning($"{sourceTag}: cannot report AP goal because the client is not connected.");
                return;
            }

            if (LaikaMod.SessionState != null && LaikaMod.SessionState.GoalReported)
            {
                LaikaMod.LogInfo($"{sourceTag}: AP goal already reported, skipping duplicate StatusUpdate.");
                return;
            }

            Type packetType = Type.GetType(
                "Archipelago.MultiClient.Net.Packets.StatusUpdatePacket, Archipelago.MultiClient.Net"
            );

            if (packetType == null)
            {
                LaikaMod.LogError($"{sourceTag}: could not find StatusUpdatePacket type.");
                return;
            }

            object packet = null;

            // Prefer a one-argument constructor if the library version exposes one.
            foreach (ConstructorInfo constructor in packetType.GetConstructors())
            {
                ParameterInfo[] parameters = constructor.GetParameters();

                if (parameters.Length != 1)
                    continue;

                try
                {
                    Type parameterType = parameters[0].ParameterType;
                    object statusValue = parameterType.IsEnum
                        ? Enum.ToObject(parameterType, 30)
                        : Convert.ChangeType(30, parameterType);

                    packet = constructor.Invoke(new object[] { statusValue });
                    break;
                }
                catch
                {
                    // Try another constructor.
                }
            }

            // Fallback for versions with a default constructor + Status property/field.
            if (packet == null)
            {
                packet = Activator.CreateInstance(packetType);

                bool statusWasSet = false;

                PropertyInfo statusProperty = packetType.GetProperty(
                    "Status",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                );

                if (statusProperty != null && statusProperty.CanWrite)
                {
                    Type statusType = statusProperty.PropertyType;
                    object statusValue = statusType.IsEnum
                        ? Enum.ToObject(statusType, 30)
                        : Convert.ChangeType(30, statusType);

                    statusProperty.SetValue(packet, statusValue, null);
                    statusWasSet = true;
                }

                if (!statusWasSet)
                {
                    FieldInfo statusField = packetType.GetField(
                        "Status",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                    );

                    if (statusField == null)
                    {
                        statusField = packetType.GetField(
                            "status",
                            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                        );
                    }

                    if (statusField != null)
                    {
                        Type statusType = statusField.FieldType;
                        object statusValue = statusType.IsEnum
                            ? Enum.ToObject(statusType, 30)
                            : Convert.ChangeType(30, statusType);

                        statusField.SetValue(packet, statusValue);
                        statusWasSet = true;
                    }
                }

                if (!statusWasSet)
                {
                    LaikaMod.LogError($"{sourceTag}: could not set StatusUpdatePacket status.");
                    return;
                }
            }

            object socket = session.Socket;
            MethodInfo sendPacketMethod = null;

            foreach (MethodInfo method in socket.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!string.Equals(method.Name, "SendPacket", StringComparison.OrdinalIgnoreCase))
                    continue;

                ParameterInfo[] parameters = method.GetParameters();

                if (parameters.Length != 1)
                    continue;

                if (!parameters[0].ParameterType.IsAssignableFrom(packetType))
                    continue;

                sendPacketMethod = method;
                break;
            }

            if (sendPacketMethod == null)
            {
                LaikaMod.LogError($"{sourceTag}: could not find Socket.SendPacket(StatusUpdatePacket).");
                return;
            }

            sendPacketMethod.Invoke(socket, new object[] { packet });

            LaikaMod.MarkGoalReported();
            LaikaMod.AnnounceAPSuccess("[AP] Goal complete! Reporting completion to Archipelago.");
            LaikaMod.LogInfo($"{sourceTag}: sent AP StatusUpdate CLIENT_GOAL.");
        }
        catch (Exception ex)
        {
            LaikaMod.LogError($"{sourceTag}: failed to report AP goal completion:\n{ex}");
        }
    }

    private void TryCloseTransport()
    {
        if (session == null)
            return;

        object[] closeTargets = new object[]
        {
        session.Socket,
        session
        };

        string[] methodNames = new string[]
        {
        "DisconnectAsync",
        "Disconnect",
        "CloseAsync",
        "Close",
        "Dispose"
        };

        foreach (object target in closeTargets)
        {
            if (target == null)
                continue;

            Type type = target.GetType();

            foreach (string methodName in methodNames)
            {
                try
                {
                    var method = type.GetMethod(methodName, Type.EmptyTypes);
                    if (method == null)
                        continue;

                    object result = method.Invoke(target, null);
                    LaikaMod.LogInfo($"AP: transport close invoked -> {type.Name}.{methodName}()");
                    return;
                }
                catch (Exception ex)
                {
                    LaikaMod.LogWarning($"AP: close attempt failed -> {type.Name}.{methodName}(): {ex.Message}");
                }
            }
        }

        LaikaMod.LogWarning("AP: no supported close/disconnect method was found on session/socket.");
    }
}
