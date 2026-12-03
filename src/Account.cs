using System;
using System.Collections.Generic;
using Microsoft.Web.WebView2.WinForms;

internal sealed class Account
{
    public Account(string service, string name)
    {
        Id = Guid.NewGuid().ToString("N");
        Service = service;
        Name = name;
    }

    public Account() { }

    public string Id { get; set; }
    public string Service { get; set; }
    public string Name { get; set; }
}

internal sealed class AccountView
{
    public AccountView(Account account, WebView2 browser)
    {
        Account = account;
        Browser = browser;
    }

    public Account Account { get; private set; }
    public WebView2 Browser { get; set; }
    public Dictionary<string, ChatSnapshotEntry> ChatSnapshot { get; set; }
    public bool ReadingChatList { get; set; }
    public bool ReadBackgroundNext { get; set; }
    public HashSet<string> PrimaryChatPeers { get; set; }
    public string LastScanSummary { get; set; }
    public string Status { get; set; }
    public int LastDiagnosticTitleCount { get; set; }
    public ulong? PendingNavigation { get; set; }
    public ulong? ReadyDocumentNavigation { get; set; }
    public int DocumentRevision { get; set; }
    public long NotificationRevision { get; set; }
    public int SessionRevision { get; set; }
    public string SessionKey { get; set; }
    public bool SessionVerified { get; set; }
    public bool RestartingBrowser { get; set; }
    public DateTime LastRestart { get; set; }
    public int ChatTransitionRequest { get; set; }
}

internal sealed class ChatSnapshotEntry
{
    public int Unread { get; set; }
    public int? PreviewHash { get; set; }
    public string LastMessageId { get; set; }
    public string Kind { get; set; }
}

internal sealed class ChatPreview
{
    public string Peer { get; set; }
    public string Kind { get; set; }
    public string Title { get; set; }
    public string Text { get; set; }
    public int Unread { get; set; }
    public string LastMessageId { get; set; }
    public string SharedChat { get; set; }
    public string SharedMessageId { get; set; }
    public string MessageSignature { get; set; }
    public bool GroupingPending { get; set; }
    public long LastMessageTime { get; set; }
    public string SentLabel { get; set; }
}

internal sealed class DiscordChatScan
{
    public ChatPreview[] Chats { get; set; }
    public int ServerMentions { get; set; }
}
