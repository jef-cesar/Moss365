namespace Moss365.Core.Pst;

/// <summary>The properties of Outlook that are written: the number and the kind of the value ([MS-OXPROPS]).</summary>
public static class PstTag
{
    // ------------------------------------------------------------------ the file, folders and tables
    public const uint RecordKey = 0x0FF90102;
    public const uint DisplayName = 0x3001001F;
    public const uint ValidFolderMask = 0x35DF0003;
    public const uint TopFolderEntryId = 0x35E00102;
    public const uint DeletedItemsEntryId = 0x35E30102;
    public const uint FinderEntryId = 0x35E70102;
    public const uint Password = 0x67FF0003;
    public const uint ContentCount = 0x36020003;
    public const uint UnreadCount = 0x36030003;
    public const uint Subfolders = 0x360A000B;
    public const uint ContainerClass = 0x3613001F;
    public const uint HiddenCount = 0x66350003;
    public const uint HiddenUnread = 0x66360003;
    public const uint RowId = 0x67F20003;
    public const uint RowVersion = 0x67F30003;
    public const uint ReplicationItem = 0x0E300003;
    public const uint ReplicationChange = 0x0E330014;
    public const uint ReplicationHistory = 0x0E340102;
    public const uint ReplicationFlags = 0x0E380003;
    public const uint CopiedHistory = 0x0E3C0102;
    public const uint CopiedItem = 0x0E3D0102;

    // ------------------------------------------------------------------ messages
    public const uint Importance = 0x00170003;
    public const uint MessageClass = 0x001A001F;
    public const uint ReadReceiptRequested = 0x0029000B;
    public const uint DeliveryReportRequested = 0x0023000B;
    public const uint Sensitivity = 0x00360003;
    public const uint Subject = 0x0037001F;
    public const uint SubmitTime = 0x00390040;
    public const uint SentRepresentingSearchKey = 0x003B0102;
    public const uint SubjectPrefix = 0x003D001F;
    public const uint SentRepresentingEntryId = 0x00410102;
    public const uint SentRepresentingName = 0x0042001F;
    public const uint ReplyRecipientEntries = 0x004F0102;
    public const uint ReplyRecipientNames = 0x0050001F;
    public const uint ToMe = 0x0057000B;
    public const uint CcMe = 0x0058000B;
    public const uint StartDate = 0x00600040;
    public const uint EndDate = 0x00610040;
    public const uint OwnerAppointmentId = 0x00620003;
    public const uint ResponseRequested = 0x0063000B;
    public const uint SentRepresentingAddressType = 0x0064001F;
    public const uint SentRepresentingAddress = 0x0065001F;
    public const uint ConversationTopic = 0x0070001F;
    public const uint ConversationIndex = 0x00710102;
    public const uint TransportHeaders = 0x007D001F;
    public const uint SenderEntryId = 0x0C190102;
    public const uint SenderName = 0x0C1A001F;
    public const uint SenderSearchKey = 0x0C1D0102;
    public const uint SenderAddressType = 0x0C1E001F;
    public const uint SenderAddress = 0x0C1F001F;
    public const uint DisplayBcc = 0x0E02001F;
    public const uint DisplayCc = 0x0E03001F;
    public const uint DisplayTo = 0x0E04001F;
    public const uint ParentDisplay = 0x0E05001F;
    public const uint DeliveryTime = 0x0E060040;
    public const uint MessageFlags = 0x0E070003;
    public const uint MessageSize = 0x0E080003;
    public const uint MessageStatus = 0x0E170003;
    public const uint ToDoItemFlags = 0x0E2B0003;
    public const uint ExchangeRemoteHeader = 0x0E2A000B;
    public const uint Body = 0x1000001F;
    public const uint Html = 0x10130102;
    public const uint NativeBody = 0x10160003;
    public const uint InternetMessageId = 0x1035001F;
    public const uint InternetReferences = 0x1039001F;
    public const uint InReplyTo = 0x1042001F;
    public const uint IconIndex = 0x10800003;
    public const uint LastVerb = 0x10810003;
    public const uint LastVerbTime = 0x10820040;
    public const uint FlagStatus = 0x10900003;
    public const uint FlagCompleteTime = 0x10910040;
    public const uint FollowupIcon = 0x10950003;
    public const uint TemporaryFlags = 0x10970003;
    public const uint CreationTime = 0x30070040;
    public const uint ModificationTime = 0x30080040;
    public const uint SearchKey = 0x300B0102;
    public const uint InternetCodepage = 0x3FDE0003;
    public const uint SenderSmtp = 0x5D01001F;
    public const uint SentRepresentingSmtp = 0x5D02001F;
    public const uint SecureSubmitFlags = 0x65C60003;
    public const uint LtpParent = 0x67F10003;

    // ------------------------------------------------------------------ recipients
    public const uint RecipientType = 0x0C150003;
    public const uint Responsibility = 0x0E0F000B;
    public const uint ObjectType = 0x0FFE0003;
    public const uint EntryId = 0x0FFF0102;
    public const uint AddressType = 0x3002001F;
    public const uint EmailAddress = 0x3003001F;
    public const uint DisplayType = 0x39000003;
    public const uint SmtpAddress = 0x39FE001F;
    public const uint SevenBitName = 0x39FF001F;
    public const uint SendRichInfo = 0x3A40000B;
    public const uint RecipientDisplayName = 0x5FF6001F;
    public const uint RecipientFlags = 0x5FFD0003;
    public const uint RecipientTrackStatus = 0x5FFF0003;
    public const uint RecipientTrackTime = 0x5FFB0040;

    // ------------------------------------------------------------------ attachments
    public const uint AttachSize = 0x0E200003;
    public const uint AttachData = 0x37010102;
    public const uint AttachExtension = 0x3703001F;
    public const uint AttachFileName = 0x3704001F;
    public const uint AttachMethod = 0x37050003;
    public const uint AttachLongFileName = 0x3707001F;
    public const uint AttachContentLocation = 0x3713001F;
    public const uint RenderingPosition = 0x370B0003;
    public const uint AttachLongPath = 0x370D001F;
    public const uint AttachMimeTag = 0x370E001F;
    public const uint AttachContentId = 0x3712001F;
    public const uint AttachFlags = 0x37140003;
    public const uint AttachmentHidden = 0x7FFE000B;

    // ------------------------------------------------------------------ contacts
    public const uint Generation = 0x3A05001F;
    public const uint GivenName = 0x3A06001F;
    public const uint BusinessPhone = 0x3A08001F;
    public const uint HomePhone = 0x3A09001F;
    public const uint Initials = 0x3A0A001F;
    public const uint Surname = 0x3A11001F;
    public const uint CompanyName = 0x3A16001F;
    public const uint Title = 0x3A17001F;
    public const uint DepartmentName = 0x3A18001F;
    public const uint OfficeLocation = 0x3A19001F;
    public const uint BusinessPhone2 = 0x3A1B001F;
    public const uint MobilePhone = 0x3A1C001F;
    public const uint HomePhone2 = 0x3A2F001F;
    public const uint Assistant = 0x3A30001F;
    public const uint Birthday = 0x3A420040;
    public const uint MiddleName = 0x3A44001F;
    public const uint NamePrefix = 0x3A45001F;
    public const uint Profession = 0x3A46001F;
    public const uint SpouseName = 0x3A48001F;
    public const uint ManagerName = 0x3A4E001F;
    public const uint Nickname = 0x3A4F001F;
    public const uint BusinessHomePage = 0x3A51001F;
    public const uint ChildrenNames = 0x3A58101F;
    public const uint HomeCity = 0x3A59001F;
    public const uint HomeCountry = 0x3A5A001F;
    public const uint HomePostalCode = 0x3A5B001F;
    public const uint HomeState = 0x3A5C001F;
    public const uint HomeStreet = 0x3A5D001F;
    public const uint OtherCity = 0x3A5F001F;
    public const uint OtherCountry = 0x3A60001F;
    public const uint OtherPostalCode = 0x3A61001F;
    public const uint OtherState = 0x3A62001F;
    public const uint OtherStreet = 0x3A63001F;

    // ------------------------------------------------------------------ the names of properties
    public const uint NameBuckets = 0x00010003;
    public const uint NameGuids = 0x00020102;
    public const uint NameEntries = 0x00030102;
    public const uint NameStrings = 0x00040102;
    public const uint NameFirstBucket = 0x10000102;

    // ------------------------------------------------------------------ the columns of the tables, as the format asks

    internal static readonly uint[] Hierarchy =
    {
        ReplicationItem, ReplicationChange, ReplicationHistory, ReplicationFlags, DisplayName, ContentCount, UnreadCount, Subfolders,
        ContainerClass, HiddenCount, HiddenUnread,
    };

    internal static readonly uint[] Contents =
    {
        Importance, MessageClass, Sensitivity, Subject, SubmitTime, SentRepresentingName, ToMe, CcMe, ConversationTopic, ConversationIndex,
        DisplayCc, DisplayTo, DeliveryTime, MessageFlags, MessageSize, MessageStatus, ReplicationItem, ReplicationChange, ReplicationHistory,
        ReplicationFlags, CopiedHistory, CopiedItem, TemporaryFlags, ModificationTime, SecureSubmitFlags,
    };

    internal static readonly uint[] Associated =
    {
        MessageClass, MessageFlags, MessageStatus, DisplayName, 0x6800001F, 0x6803000B, 0x68051003, 0x70030003, 0x70040102, 0x70050102,
        0x7006001F, 0x70070003,
    };

    internal static readonly uint[] Search =
    {
        Importance, MessageClass, Sensitivity, MessageFlags, MessageStatus, Subject, SentRepresentingName, ToMe, DisplayCc, DisplayTo,
        ParentDisplay, DeliveryTime, MessageSize, ExchangeRemoteHeader, ModificationTime, LtpParent,
    };

    internal static readonly uint[] Recipients =
    {
        RecipientType, Responsibility, RecordKey, ObjectType, EntryId, DisplayName, AddressType, EmailAddress, SearchKey, DisplayType,
        SevenBitName, SendRichInfo,
    };

    internal static readonly uint[] MoreOfRecipients =
    {
        SmtpAddress, RecipientDisplayName, RecipientFlags, RecipientTrackStatus, RecipientTrackTime,
    };

    internal static readonly uint[] Attachments = { AttachSize, AttachFileName, AttachMethod, RenderingPosition };
}
