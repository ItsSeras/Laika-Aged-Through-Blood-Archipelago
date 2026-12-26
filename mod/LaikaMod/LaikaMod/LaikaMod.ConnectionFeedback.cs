using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Enums;
using System;
using System.Net;
using System.Net.Sockets;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Keep credentials and raw server messages out of UI, logs and save data for
// the status line. The actual connection settings still use the slot config.
internal static class APConnectionHelp
{
    internal const string LocalHost = "This is a listening address. Use 127.0.0.1 if the server is on this PC.";
    internal const string InvalidPort = "Invalid port. Enter the room's port from 1 to 65535.";
    internal const string InvalidHost = "Invalid host. Enter a server name or IP address without a path.";
    internal const string NoServer = "No server answered. Check the host and port and make sure the room is running.";
    internal const string Timeout = "Connection timed out. Check the room address and port, then try again.";
    internal const string NotFound = "Host not found. Check the spelling or use the server's IP address.";

    internal static string Validate(string host, int port, string slotName)
    {
        if (string.IsNullOrWhiteSpace(host)) return "Enter a host. Use 127.0.0.1 for a server on this PC.";
        string name = host;
        if (name.StartsWith("wss://", StringComparison.Ordinal)) name = name.Substring(6);
        else if (name.StartsWith("ws://", StringComparison.Ordinal)) name = name.Substring(5);
        if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', '?', '#', '@' }) >= 0)
            return InvalidHost;

        if (IPAddress.TryParse(name, out var address))
        {
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
                return LocalHost;
            if (address.AddressFamily == AddressFamily.InterNetwork && name != address.ToString())
                return "Enter the complete IP address, such as 127.0.0.1.";
        }
        else
        {
            if (name.Contains(":")) return "Put the port in the Port field. Enter only the server address in Host.";
            if (Uri.CheckHostName(name) != UriHostNameType.Dns ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^[0-9.]+$"))
                return InvalidHost;
        }
        if (port < 1 || port > 65535) return InvalidPort;
        if (string.IsNullOrWhiteSpace(slotName)) return "Slot Name is empty. Enter your player name from the YAML.";
        return null;
    }

    internal static string Endpoint(string host, int port)
    {
        // MultiClient's host/port overload treats any colon as an explicit port.
        int scheme = host.IndexOf("://", StringComparison.Ordinal);
        string address = scheme < 0 ? host : host.Substring(scheme + 3);
        if (!address.Contains(":")) return host;
        return host.Substring(0, host.Length - address.Length) + "[" + address.Trim('[', ']') + "]:" + port;
    }

    internal static string Explain(LoginFailure failure, Exception exception = null)
    {
        if (failure?.ErrorCodes != null)
        {
            foreach (var code in failure.ErrorCodes)
            {
                switch (code)
                {
                    case ConnectionRefusedError.InvalidSlot:
                        return "Slot name not found in this room. Check your YAML name and the room port.";
                    case ConnectionRefusedError.InvalidPassword:
                        return "Incorrect or missing room password. Check the Password field.";
                    case ConnectionRefusedError.InvalidGame:
                        return "This slot belongs to a different game. Choose your Laika slot.";
                    case ConnectionRefusedError.SlotAlreadyTaken:
                        return "Slot already in use. Disconnect the other client and try again.";
                    case ConnectionRefusedError.IncompatibleVersion:
                        return "Incompatible client or server version. Check for an update.";
                    case ConnectionRefusedError.InvalidItemsHandling:
                        return "The server rejected the item settings. Check the mod and server versions.";
                }
            }
        }

        var cause = exception?.GetBaseException();
        if (cause is UriFormatException) return InvalidHost;
        if (cause is TimeoutException) return Timeout;
        if (cause is SocketException socket)
        {
            switch (socket.SocketErrorCode)
            {
                case SocketError.HostNotFound:
                case SocketError.NoData:
                case SocketError.TryAgain: return NotFound;
                case SocketError.TimedOut: return Timeout;
                case SocketError.ConnectionRefused: return NoServer;
            }
        }

        // Some transports give MultiClient only the underlying exception text.
        string detail = (string.Join(" ", failure?.Errors ?? Array.Empty<string>()) + " " + cause?.Message).ToLowerInvariant();
        if (detail.Contains("no such host") || detail.Contains("name could not be resolved") ||
            detail.Contains("name resolution") || detail.Contains("host not found") ||
            detail.Contains("could not resolve host") || detail.Contains("name or service not known")) return NotFound;
        if (detail.Contains("timed out") || detail.Contains("timeout")) return Timeout;
        if (detail.Contains("certificate") || detail.Contains("tls") || detail.Contains("ssl"))
            return "Secure connection failed. Check the server address and certificate.";
        if (detail.Contains("refused") || detail.Contains("unable to connect") ||
            detail.Contains("unreachable") || detail.Contains("could not connect")) return NoServer;
        if (failure?.ErrorCodes?.Length > 0)
            return "The server refused the login. Check the room, slot name and password.";
        return "Connection failed. Check the host, port and that the Archipelago room is open.";
    }
}

public partial class LaikaMod
{
    private static TMP_Text connectionFeedback;
    private static int feedbackSlot = -1;
    private static string feedbackMessage;
    private static bool feedbackError;

    internal static void SetConnectionFeedback(string message = null, bool error = false)
    {
        feedbackSlot = ActiveSaveSlotIndex;
        feedbackMessage = message;
        feedbackError = error;
        RefreshConnectionFeedback();
    }

    private static void AddConnectionFeedback(Transform parent)
    {
        var label = AddAPLabel(parent, "");
        label.gameObject.name = "APConnectionFeedback";
        label.raycastTarget = false;
        label.richText = false;
        label.enableWordWrapping = true;
        label.enableAutoSizing = true;
        label.fontSizeMin = 18f;
        label.fontSizeMax = 23f;
        label.alignment = TextAlignmentOptions.Center;
        label.rectTransform.sizeDelta = new Vector2(500f, 62f);
        connectionFeedback = label;
        RefreshConnectionFeedback();
    }

    private static void RefreshConnectionFeedback()
    {
        if (!ShowAPSettingsPopup || connectionFeedback == null || APSettingsPanelObject == null) return;
        var client = ArchipelagoClientManager.Instance;
        bool busy = client?.IsConnecting == true;
        bool online = client?.IsConnected == true;
        bool hasNotice = feedbackSlot == ActiveSaveSlotIndex && !string.IsNullOrEmpty(feedbackMessage);
        string message;
        var color = new Color(0.96f, 0.86f, 0.73f);
        if (SessionState?.APEnabled != true) message = "Enable Archipelago above to connect.";
        else if (online)
        {
            message = "Connected Successfully!\nDisconnect to edit connection settings.";
            color = new Color(0.55f, 0.95f, 0.81f);
        }
        else if (busy) message = "Connecting...";
        else if (hasNotice)
        {
            message = feedbackMessage;
            if (feedbackError) color = new Color(1f, 0.52f, 0.46f);
        }
        else message = "Hosting on this PC? Use 127.0.0.1 as Host.";
        connectionFeedback.text = message;
        connectionFeedback.color = color;

        // Prevent edits from changing the saved identity of a live session.
        foreach (var input in APSettingsPanelObject.GetComponentsInChildren<TMP_InputField>(true))
            if (input.gameObject.name == "APConnectionInput") input.readOnly = busy || online;
        foreach (var button in APSettingsPanelObject.GetComponentsInChildren<Button>(true))
        {
            if (button.name == "APSettingsButton_Connect")
                button.interactable = SessionState?.APEnabled == true && !busy && !online;
            if (button.name == "APSettingsButton_Disconnect")
                button.interactable = busy || online;
        }
    }

    internal static void RefreshTitleConnection(bool reloadOptions = false)
    {
        if (!ShowAPSettingsPopup) return;
        if (reloadOptions && APSettingsPanelObject != null)
        {
            // The room can change DeathLink, Death Amnesty and teleport options.
            APSettingsPanelObject.SetActive(false);
            Destroy(APSettingsPanelObject);
            APSettingsPanelObject = null;
            EnsureAPSettingsPanelExists();
            APSettingsPanelObject.SetActive(true);
        }
        RefreshConnectionFeedback();
        UpdateTitleScreenAPPanel();
        RefreshVisibleSaveSlotAPLabels();
    }
}
