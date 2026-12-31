#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.0.0' }

# Pester tests for Exchange.ps1 (the script the app starts in a separate PowerShell process).
# The Exchange cmdlets are faked; the script runs with -ZonderVerbinding.

BeforeAll {
    $script:Script = Join-Path $PSScriptRoot '..\..\src\Moss365.Connections\Exchange\Exchange.ps1'
    $global:ExoAanroepen = [System.Collections.Generic.List[string]]::new()

    function global:Add-DistributionGroupMember { param($Identity, $Member, [switch]$BypassSecurityGroupManagerCheck, $ErrorAction)
        if ($Member -eq 'al@test.be') { throw "The recipient al@test.be is already a member of the group $Identity." }
        $global:ExoAanroepen.Add("Add $Identity $Member") }
    function global:Remove-DistributionGroupMember { param($Identity, $Member, [switch]$BypassSecurityGroupManagerCheck, $Confirm, $ErrorAction)
        $global:ExoAanroepen.Add("Remove $Identity $Member") }
    function global:Set-CalendarProcessing { param($Identity, $AutomateProcessing, $BookingWindowInDays, $AllowConflicts, $DeleteSubject, $ErrorAction)
        $global:ExoAanroepen.Add("Cal $Identity $($BookingWindowInDays.GetType().Name)=$BookingWindowInDays $($DeleteSubject.GetType().Name)=$DeleteSubject") }
    function global:Set-Place { param($Identity, $Floor, $Capacity, $Building, $City, $Street, $PostalCode, $CountryOrRegion, $AudioDeviceName, $VideoDeviceName, $DisplayDeviceName, $IsWheelChairAccessible, $ErrorAction)
        if ($City -or $null -ne $IsWheelChairAccessible) { $global:ExoAanroepen.Add("PlaceR21 $Identity $City $Street Wheel=$IsWheelChairAccessible/$($IsWheelChairAccessible.GetType().Name) Video=$VideoDeviceName"); return }
        $global:ExoAanroepen.Add("Place $Identity $Floor $Capacity") }
    function global:Set-MailboxFolderPermission { param($Identity, $User, $AccessRights, $ErrorAction)
        if ($Identity -like '*:\Calendar') { throw 'map niet gevonden' }
        $global:ExoAanroepen.Add("Perm $Identity $User $AccessRights") }
    function global:Set-Mailbox { param($Identity, $Type, $DisplayName, $HiddenFromAddressListsEnabled, $ForwardingSmtpAddress, $DeliverToMailboxAndForward, $MessageCopyForSentAsEnabled, $MessageCopyForSendOnBehalfEnabled, $GrantSendOnBehalfTo, $WindowsEmailAddress, $ErrorAction)
        if ($Type) { $global:ExoAanroepen.Add("Mbx $Identity $Type"); return }
        if ($WindowsEmailAddress) { $global:ExoAanroepen.Add("SetMbxPrimary $Identity $WindowsEmailAddress"); return }
        if ($null -ne $MessageCopyForSentAsEnabled -or $null -ne $GrantSendOnBehalfTo) {
            $global:ExoAanroepen.Add("SetMbxR21 $Identity Copy=$MessageCopyForSentAsEnabled/$($MessageCopyForSentAsEnabled.GetType().Name) OnBehalf=$($GrantSendOnBehalfTo -join ',')/$(@($GrantSendOnBehalfTo).Count)"); return
        }
        $fwd = if ($PSBoundParameters.ContainsKey('ForwardingSmtpAddress')) { if ($null -eq $ForwardingSmtpAddress) { 'NULL' } else { $ForwardingSmtpAddress } } else { '-' }
        $global:ExoAanroepen.Add("SetMbx $Identity Fwd=$fwd Hidden=$HiddenFromAddressListsEnabled") }
    function global:Get-EXOMailbox { param($Identity, $RecipientTypeDetails, $ResultSize, $Properties)
        if (@($RecipientTypeDetails) -contains 'RoomMailbox' -or $Identity -eq 'rm-a@test.be') {
            return [pscustomobject]@{ DisplayName = 'Zaal A'; Alias = 'rm-a'; PrimarySmtpAddress = 'rm-a@test.be'; HiddenFromAddressListsEnabled = $false }
        }
        [pscustomobject]@{ RecipientTypeDetails = 'SharedMailbox'; DisplayName = 'Info'; Alias = 'info'; PrimarySmtpAddress = 'info@test.be'; HiddenFromAddressListsEnabled = $true
            IsDirSynced = $false; ForwardingSmtpAddress = 'smtp:x@fabrikam.com'; ForwardingAddress = $null; DeliverToMailboxAndForward = $true } }
    function global:Get-MailboxAutoReplyConfiguration { param($Identity, $ErrorAction) [pscustomobject]@{ AutoReplyState = 'Enabled'; InternalMessage = 'Afwezig'; ExternalMessage = '' } }
    function global:Get-EXOMailboxPermission { param($Identity, $ErrorAction)
        @([pscustomobject]@{ User = 'sg@test.be'; AccessRights = @('FullAccess'); IsInherited = $false }, [pscustomobject]@{ User = 'NT AUTHORITY\SELF'; AccessRights = @('FullAccess'); IsInherited = $false }
            [pscustomobject]@{ User = 'Interne Naam2'; AccessRights = @('FullAccess'); IsInherited = $false }) }
    # R21: the working hours of a room
    function global:Get-MailboxCalendarConfiguration { param($Identity, $ErrorAction)
        [pscustomobject]@{ WorkDays = 'Weekdays'; WorkingHoursStartTime = [timespan]'08:30:00'; WorkingHoursEndTime = [timespan]'17:00:00'; WorkingHoursTimeZone = 'W. Europe Standard Time' } }
    function global:Set-MailboxCalendarConfiguration { param($Identity, $WorkDays, $WorkingHoursStartTime, $WorkingHoursEndTime, $WorkingHoursTimeZone, $ErrorAction)
        $global:ExoAanroepen.Add("Werkuren $Identity $WorkDays $WorkingHoursStartTime/$($WorkingHoursStartTime.GetType().Name) $WorkingHoursEndTime $WorkingHoursTimeZone") }
    # R21: mail contacts
    function global:Get-MailContact { param($Identity, $ResultSize, $ErrorAction)
        [pscustomobject]@{ Guid = [guid]'11111111-1111-1111-1111-111111111111'; DisplayName = 'Jan Extern'; Name = 'Jan Extern'; Alias = 'jan.extern'
            ExternalEmailAddress = 'SMTP:jan@fabrikam.com'; PrimarySmtpAddress = 'jan@fabrikam.com'; HiddenFromAddressListsEnabled = $false; IsDirSynced = $false } }
    function global:Get-Contact { param($Identity, $RecipientTypeDetails, $ResultSize, $ErrorAction)
        [pscustomobject]@{ Guid = [guid]'11111111-1111-1111-1111-111111111111'; FirstName = 'Jan'; LastName = 'Extern'; Company = 'Fabrikam'; Title = 'Adviseur'; Phone = '+32 9 000 00 00' } }
    function global:New-MailContact { param($Name, $DisplayName, $ExternalEmailAddress, $Alias, $FirstName, $LastName, $ErrorAction)
        $global:ExoAanroepen.Add("NewContact $Name $ExternalEmailAddress $Alias")
        [pscustomobject]@{ Guid = [guid]'22222222-2222-2222-2222-222222222222' } }
    function global:Set-MailContact { param($Identity, $DisplayName, $ExternalEmailAddress, $HiddenFromAddressListsEnabled, $ErrorAction)
        $global:ExoAanroepen.Add("SetMailContact $Identity $DisplayName $ExternalEmailAddress Hidden=$HiddenFromAddressListsEnabled/$(if ($null -ne $HiddenFromAddressListsEnabled) { $HiddenFromAddressListsEnabled.GetType().Name })") }
    function global:Set-Contact { param($Identity, $FirstName, $LastName, $Company, $Title, $Phone, $ErrorAction)
        $global:ExoAanroepen.Add("SetContact $Identity Company=$(if ($null -eq $Company -and $PSBoundParameters.ContainsKey('Company')) { 'NULL' } else { $Company }) Title=$Title") }
    function global:Get-Recipient { param($Identity, $ErrorAction)
        $type = @{ 'Interne Naam2' = 'UserMailbox'; 'rm-a@test.be' = 'RoomMailbox'; 'info@test.be' = 'SharedMailbox'; 'sg@test.be' = 'MailUniversalSecurityGroup'; 'jan@fabrikam.com' = 'MailContact' }
        if ($Identity -eq 'Interne Naam2') { return [pscustomobject]@{ PrimarySmtpAddress = 'intern@test.be'; RecipientTypeDetails = 'UserMailbox' } }
        if ($type.ContainsKey($Identity)) { return [pscustomobject]@{ PrimarySmtpAddress = $Identity; RecipientTypeDetails = $type[$Identity] } }
        throw "couldn't be found" }
    function global:Get-EXORecipientPermission { param($Identity, $ErrorAction) @([pscustomobject]@{ Trustee = 'bo@test.be'; AccessRights = @('SendAs') }) }
    function global:Get-DistributionGroup { param($Identity, $ResultSize)
        [pscustomobject]@{ Identity = 'sg'; RecipientTypeDetails = 'MailUniversalSecurityGroup'; DisplayName = 'SG'; Alias = 'sg'; PrimarySmtpAddress = 'sg@test.be'; IsDirSynced = $false; MemberJoinRestriction = 'Closed'; ManagedBy = @('an', 'bo') } }
    function global:Get-DistributionGroupMember { param($Identity, $ResultSize, $ErrorAction) [pscustomobject]@{ PrimarySmtpAddress = 'an@test.be'; DisplayName = 'An' } }
    function global:Set-DistributionGroup { param($Identity, $DisplayName, $PrimarySmtpAddress, $ManagedBy, $HiddenFromAddressListsEnabled, $RequireSenderAuthenticationEnabled, $MemberJoinRestriction, [switch]$BypassSecurityGroupManagerCheck, $ErrorAction)
        if ($ManagedBy) { $global:ExoAanroepen.Add("Beheer $Identity " + (($ManagedBy.Keys | Sort-Object | ForEach-Object { "$_=$($ManagedBy[$_])" }) -join ' ')); return }
        if ($null -ne $HiddenFromAddressListsEnabled -or $null -ne $RequireSenderAuthenticationEnabled -or $MemberJoinRestriction) {
            $global:ExoAanroepen.Add("SetDgOpt $Identity Hidden=$HiddenFromAddressListsEnabled/$($HiddenFromAddressListsEnabled.GetType().Name) Auth=$RequireSenderAuthenticationEnabled Join=$MemberJoinRestriction"); return
        }
        $global:ExoAanroepen.Add("SetDg $Identity $DisplayName $PrimarySmtpAddress") }
    function global:Set-MailboxAutoReplyConfiguration { param($Identity, $AutoReplyState, $InternalMessage, $ExternalMessage, $ErrorAction)
        $global:ExoAanroepen.Add("Auto $Identity $AutoReplyState $InternalMessage") }
    function global:Add-MailboxPermission { param($Identity, $User, $AccessRights, $InheritanceType, [switch]$AutoMapping, $ErrorAction)
        if ($Identity -eq 'nieuw@test.be' -and -not $global:NieuwBestaat) { $global:NieuwBestaat = $true; throw "The operation couldn't be performed because object 'nieuw@test.be' couldn't be found." }
        $global:ExoAanroepen.Add("AddFull $Identity $User AutoMapping=$($AutoMapping.IsPresent)") }
    function global:Add-RecipientPermission { param($Identity, $Trustee, $AccessRights, $Confirm, $ErrorAction) $global:ExoAanroepen.Add("AddSendAs $Identity $Trustee") }
    function global:Remove-MailboxPermission { param($Identity, $User, $AccessRights, $InheritanceType, $Confirm, $ErrorAction) $global:ExoAanroepen.Add("DelFull $Identity $User") }
    function global:Remove-RecipientPermission { param($Identity, $Trustee, $AccessRights, $Confirm, $ErrorAction)
        if ($Trustee -eq 'weg@test.be') { throw "The ACE doesn't exist on the object." }
        $global:ExoAanroepen.Add("DelSendAs $Identity $Trustee") }
    function global:New-Mailbox { param([switch]$Shared, $Name, $DisplayName, $Alias, $PrimarySmtpAddress, $ErrorAction) $global:ExoAanroepen.Add("NewMbx Shared=$($Shared.IsPresent) $PrimarySmtpAddress $Alias") }
    function global:New-DistributionGroup { param($Name, $DisplayName, $Alias, $PrimarySmtpAddress, $Type, $MemberJoinRestriction, $MemberDepartRestriction, $ErrorAction)
        $global:ExoAanroepen.Add("NewDg $Type $Name $PrimarySmtpAddress $MemberJoinRestriction") }
    function global:Get-CalendarProcessing { param($Identity, $ErrorAction)
        [pscustomobject]@{ AutomateProcessing = 'AutoAccept'; BookingWindowInDays = 600; MaximumDurationInMinutes = 1440; AllowConflicts = $false
            AllowRecurringMeetings = $true; AddOrganizerToSubject = $true; DeleteSubject = $true; AllBookInPolicy = $true; AllRequestInPolicy = $false
            BookInPolicy = @(); ResourceDelegates = @('a@test.be', 'b@test.be') } }
    function global:Get-Place { param($Identity, $ErrorAction) [pscustomobject]@{ Building = 'Gemeentehuis'; Floor = 2; FloorLabel = '2'; Capacity = 8 } }
    function global:Get-MailboxFolderPermission { param($Identity, $ErrorAction)
        @([pscustomobject]@{ User = 'Default'; AccessRights = @('Reviewer') }, [pscustomobject]@{ User = 'Anonymous'; AccessRights = @('None') }) }

    function script:Voer {
        param([object[]]$Opdrachten)
        $global:ExoAanroepen.Clear()
        $in = Join-Path $TestDrive ('in-' + [guid]::NewGuid() + '.json')
        $uit = Join-Path $TestDrive ('uit-' + [guid]::NewGuid() + '.json')
        ConvertTo-Json -InputObject @($Opdrachten) -Depth 5 | Set-Content -LiteralPath $in -Encoding UTF8
        & $script:Script -Opdrachten $in -Uitvoer $uit -ZonderVerbinding -WachtSeconden 0
        return @(Get-Content -LiteralPath $uit -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
}

AfterAll {
    Remove-Variable -Name ExoAanroepen -Scope Global -ErrorAction SilentlyContinue
    foreach ($f in 'Add-DistributionGroupMember', 'Remove-DistributionGroupMember', 'Set-CalendarProcessing', 'Set-Place', 'Set-MailboxFolderPermission',
        'Set-Mailbox', 'Get-EXOMailbox', 'Get-CalendarProcessing', 'Get-Place', 'Get-MailboxFolderPermission', 'Get-MailboxAutoReplyConfiguration',
        'Get-EXOMailboxPermission', 'Get-EXORecipientPermission', 'Get-DistributionGroup', 'Get-DistributionGroupMember', 'Set-DistributionGroup',
        'Set-MailboxAutoReplyConfiguration', 'Add-MailboxPermission', 'Add-RecipientPermission', 'Remove-MailboxPermission', 'Remove-RecipientPermission',
        'New-Mailbox', 'New-DistributionGroup', 'Get-Recipient') {
        Remove-Item -Path "function:global:$f" -ErrorAction SilentlyContinue
    }
}

Describe 'Exchange.ps1' {
    It 'adds a member and treats "already a member" as succeeded' {
        $r = Voer @(
            @{ id = '1'; op = 'LidToevoegen'; params = @{ Identity = 'sg@test.be'; Member = 'eva@test.be' } }
            @{ id = '2'; op = 'LidToevoegen'; params = @{ Identity = 'sg@test.be'; Member = 'al@test.be' } }
        )
        $r.Count | Should -Be 2
        $r[0].status | Should -Be 'Gelukt'
        $r[1].status | Should -Be 'Gelukt'
        $r[1].melding | Should -Be 'Was al lid.'
        $global:ExoAanroepen | Should -Contain 'Add sg@test.be eva@test.be'
    }

    It 'converts numbers and yes/no values to the right type' {
        $r = Voer @(@{ id = 'c'; op = 'Agendaverwerking'; params = @{ Identity = 'rm@test.be'; BookingWindowInDays = '180'; DeleteSubject = 'False' } })
        $r[0].status | Should -Be 'Gelukt'
        $global:ExoAanroepen[0] | Should -Be 'Cal rm@test.be Int32=180 Boolean=False'
    }

    It 'refuses a command or parameter that is not allowed' {
        $r = Voer @(
            @{ id = 'x'; op = 'Remove-Mailbox'; params = @{ Identity = 'iemand@test.be' } }
            @{ id = 'y'; op = 'LidToevoegen'; params = @{ Identity = 'sg@test.be'; Member = 'eva@test.be'; Confirm = 'False' } }
            @{ id = 'z'; op = 'Agendaverwerking'; params = @{ Identity = 'rm@test.be'; BookingWindowInDays = '1; Remove-Mailbox x' } }
        )
        $r | ForEach-Object { $_.status | Should -Be 'Mislukt' }
        $r[0].melding | Should -Match 'not allowed'
        $r[1].melding | Should -Match 'not allowed'
        $r[2].melding | Should -Match 'not a whole number'
        $global:ExoAanroepen.Count | Should -Be 0
    }

    It 'sets the calendar permission on the Dutch folder when Calendar does not exist, and refuses unknown permissions' {
        $r = Voer @(
            @{ id = 'p'; op = 'AgendaRecht'; params = @{ Identity = 'rm@test.be'; User = 'Default'; AccessRights = 'Reviewer' } }
            @{ id = 'q'; op = 'AgendaRecht'; params = @{ Identity = 'rm@test.be'; User = 'Default'; AccessRights = 'Alles' } }
        )
        $r[0].status | Should -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'Perm rm@test.be:\Agenda Default Reviewer'
        $r[1].status | Should -Be 'Mislukt'
    }

    It 'reads the rooms in the format of the app' {
        $r = Voer @(@{ id = 'rooms'; op = 'LeesRooms'; params = @{} })
        $r[0].status | Should -Be 'Gelukt'
        $room = @($r[0].data)[0]
        $room.Smtp | Should -Be 'rm-a@test.be'
        $room.BookingWindowInDays | Should -Be '600'
        $room.Capaciteit | Should -Be '8'
        $room.ResourceDelegates | Should -Be 'a@test.be|b@test.be'
        $room.AgendaRechten | Should -Be 'Default=Reviewer|Anonymous=None'
    }

    It 'converts a mailbox to shared and removes a member' {
        $r = Voer @(
            @{ id = 'm'; op = 'NaarGedeeld'; params = @{ Identity = 'eva@test.be' } }
            @{ id = 'n'; op = 'LidVerwijderen'; params = @{ Identity = 'sg@test.be'; Member = 'eva@test.be' } }
        )
        ($r | Where-Object status -eq 'Gelukt').Count | Should -Be 2
        $global:ExoAanroepen | Should -Contain 'Mbx eva@test.be Shared'
        $global:ExoAanroepen | Should -Contain 'Remove sg@test.be eva@test.be'
    }

    It 'manages permissions on a mailbox, also right after creating it' {
        $global:NieuwBestaat = $false
        $r = Voer @(
            @{ id = 'a'; op = 'PostvakAanmaken'; params = @{ Name = 'Nieuw'; DisplayName = 'Nieuw'; Alias = 'nieuw'; PrimarySmtpAddress = 'nieuw@test.be' } }
            @{ id = 'b'; op = 'GroepAanmaken'; params = @{ Name = 'SG-SM-nieuw-Full'; DisplayName = 'SG-SM-nieuw-Full'; Alias = 'SG-SM-nieuw-Full'; PrimarySmtpAddress = 'sg-sm-nieuw-full@test.be' } }
            @{ id = 'c'; op = 'RechtToevoegen'; params = @{ Identity = 'nieuw@test.be'; Recht = 'FullAccess'; Trustee = 'sg-sm-nieuw-full@test.be' } }
            @{ id = 'd'; op = 'RechtToevoegen'; params = @{ Identity = 'nieuw@test.be'; Recht = 'SendAs'; Trustee = 'sg-sm-nieuw-full@test.be' } }
            @{ id = 'e'; op = 'RechtVerwijderen'; params = @{ Identity = 'info@test.be'; Recht = 'SendAs'; Trustee = 'bo@test.be' } }
            @{ id = 'f'; op = 'RechtVerwijderen'; params = @{ Identity = 'info@test.be'; Recht = 'SendAs'; Trustee = 'weg@test.be' } }
            @{ id = 'g'; op = 'RechtToevoegen'; params = @{ Identity = 'info@test.be'; Recht = 'Owner'; Trustee = 'x@test.be' } }
        )
        ($r | Where-Object status -eq 'Gelukt').Count | Should -Be 6
        ($r | Where-Object id -eq 'f').melding | Should -Match 'al niet meer'
        ($r | Where-Object id -eq 'g').melding | Should -Match 'Unknown mailbox permission'
        $global:ExoAanroepen | Should -Contain 'NewMbx Shared=True nieuw@test.be nieuw'
        $global:ExoAanroepen | Should -Contain 'NewDg Security SG-SM-nieuw-Full sg-sm-nieuw-full@test.be Closed'
        $global:ExoAanroepen | Should -Contain 'AddFull nieuw@test.be sg-sm-nieuw-full@test.be AutoMapping=False'
        $global:ExoAanroepen | Should -Contain 'AddSendAs nieuw@test.be sg-sm-nieuw-full@test.be'
        $global:ExoAanroepen | Should -Contain 'DelSendAs info@test.be bo@test.be'
    }

    It 'creates a distribution list, and refuses an unknown group type (0.8)' {
        $r = Voer @(
            @{ id = 'a'; op = 'GroepAanmaken'; params = @{ Name = 'Feest'; DisplayName = 'Feest'; Alias = 'feest'; PrimarySmtpAddress = 'feest@test.be'; Type = 'Distribution' } }
            @{ id = 'b'; op = 'GroepAanmaken'; params = @{ Name = 'X'; DisplayName = 'X'; Alias = 'x'; PrimarySmtpAddress = 'x@test.be'; Type = 'Dynamic' } }
        )
        ($r | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'b').melding | Should -Match 'Unknown group type'
        $global:ExoAanroepen | Should -Contain 'NewDg Distribution Feest feest@test.be Closed'
    }

    It 'configures a mailbox and a group' {
        $r = Voer @(
            @{ id = 'a'; op = 'PostvakInstellen'; params = @{ Identity = 'info@test.be'; ForwardingSmtpAddress = ''; HiddenFromAddressListsEnabled = 'True' } }
            @{ id = 'b'; op = 'AutoAntwoord'; params = @{ Identity = 'info@test.be'; AutoReplyState = 'Enabled'; InternalMessage = 'Afwezig' } }
            @{ id = 'c'; op = 'AutoAntwoord'; params = @{ Identity = 'info@test.be'; AutoReplyState = 'Misschien' } }
            @{ id = 'd'; op = 'GroepInstellen'; params = @{ Identity = 'sg@test.be'; DisplayName = 'SG nieuw' } }
            @{ id = 'e'; op = 'Beheerder'; params = @{ Identity = 'sg@test.be'; Toevoegen = 'an@test.be' } }
        )
        ($r | Where-Object status -eq 'Gelukt').Count | Should -Be 4
        $global:ExoAanroepen | Should -Contain 'SetMbx info@test.be Fwd=NULL Hidden=True'
        $global:ExoAanroepen | Should -Contain 'Auto info@test.be Enabled Afwezig'
        $global:ExoAanroepen | Should -Contain 'SetDg sg@test.be SG nieuw '
        $global:ExoAanroepen | Should -Contain 'Beheer sg@test.be Add=an@test.be'
    }

    It 'sets the mail settings of a group with booleans and only the known ways to join (R21)' {
        $r = Voer @(
            @{ id = 'a'; op = 'GroepInstellen'; params = @{ Identity = 'sg@test.be'; HiddenFromAddressListsEnabled = 'True'; RequireSenderAuthenticationEnabled = 'False'; MemberJoinRestriction = 'ApprovalRequired' } }
            @{ id = 'b'; op = 'GroepInstellen'; params = @{ Identity = 'sg@test.be'; MemberJoinRestriction = 'IedereenMag' } }
            @{ id = 'c'; op = 'GroepInstellen'; params = @{ Identity = 'sg@test.be'; HiddenFromAddressListsEnabled = 'Misschien' } }
        )
        ($r | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'b').status | Should -Not -Be 'Gelukt'
        ($r | Where-Object id -eq 'c').status | Should -Not -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'SetDgOpt sg@test.be Hidden=True/Boolean Auth=False Join=ApprovalRequired'
        $r2 = Voer @(@{ id = 'd'; op = 'GroepInstellen'; params = @{ Identity = 'sg@test.be'; HiddenFromAddressListsEnabled = 'False' } })
        $r2[0].status | Should -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'SetDgOpt sg@test.be Hidden=False/Boolean Auth= Join='
    }

    It 'reads and sets the working hours of a room, only known days and times (R21)' {
        $r = Voer @(@{ id = 'r'; op = 'LeesRooms'; params = @{} })
        $room = @($r[0].data)[0]
        ($room.WerkDagen, $room.WerkBegin, $room.WerkEinde, $room.WerkTijdzone) | Should -Be @('Weekdays', '08:30', '17:00', 'W. Europe Standard Time')
        $w = Voer @(
            @{ id = 'a'; op = 'Werkuren'; params = @{ Identity = 'rm-a@test.be'; WorkDays = 'Monday,Tuesday'; WorkingHoursStartTime = '07:45'; WorkingHoursEndTime = '16:00' } }
            @{ id = 'b'; op = 'Werkuren'; params = @{ Identity = 'rm-a@test.be'; WorkDays = 'Maandag' } }
            @{ id = 'c'; op = 'Werkuren'; params = @{ Identity = 'rm-a@test.be'; WorkingHoursStartTime = '7u45' } }
        )
        ($w | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($w | Where-Object id -eq 'b').status | Should -Not -Be 'Gelukt'
        ($w | Where-Object id -eq 'c').status | Should -Not -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'Werkuren rm-a@test.be Monday,Tuesday 07:45:00/TimeSpan 16:00:00 '
    }

    It 'sets the address and the equipment of a room (R21)' {
        $r = Voer @(@{ id = 'a'; op = 'Place'; params = @{ Identity = 'rm-a@test.be'; City = 'Gent'; Street = 'Kouter 1'; IsWheelChairAccessible = 'False'; VideoDeviceName = 'Camera' } })
        $r[0].status | Should -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'PlaceR21 rm-a@test.be Gent Kouter 1 Wheel=False/Boolean Video=Camera'
    }

    It 'sets the copy of sent items and who sends on behalf of a mailbox (R21)' {
        $r = Voer @(
            @{ id = 'a'; op = 'PostvakInstellen'; params = @{ Identity = 'info@test.be'; MessageCopyForSentAsEnabled = 'True'; GrantSendOnBehalfTo = 'an@test.be|bo@test.be' } }
            @{ id = 'b'; op = 'PostvakInstellen'; params = @{ Identity = 'info@test.be'; MessageCopyForSentAsEnabled = 'Misschien' } }
        )
        ($r | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'b').status | Should -Not -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'SetMbxR21 info@test.be Copy=True/Boolean OnBehalf=an@test.be,bo@test.be/2'
    }

    It 'reads mail contacts with their details, also one again by address (R21)' {
        $r = Voer @(@{ id = 'p'; op = 'LeesPostvakken'; params = @{} })
        $c = @($r[0].data.Contacten)[0]
        ($c.Extern, $c.Smtp, $c.Bedrijf, $c.Functie, $c.Voornaam) | Should -Be @('jan@fabrikam.com', 'jan@fabrikam.com', 'Fabrikam', 'Adviseur', 'Jan')
        $o = Voer @(@{ id = 'o'; op = 'LeesObjecten'; params = @{ Adressen = 'jan@fabrikam.com' } })
        @($o[0].data.Contacten)[0].Alias | Should -Be 'jan.extern'
    }

    It 'creates a mail contact and changes it, never with an empty address (R21)' {
        $r = Voer @(
            @{ id = 'a'; op = 'ContactAanmaken'; params = @{ Name = 'Piet Extern'; DisplayName = 'Piet Extern'; ExternalEmailAddress = 'piet@fabrikam.com'; Alias = 'piet.extern'; Company = 'Fabrikam' } }
            @{ id = 'b'; op = 'ContactInstellen'; params = @{ Identity = 'jan@fabrikam.com'; DisplayName = 'Jan (Fabrikam)'; HiddenFromAddressListsEnabled = 'True'; Company = ''; Title = 'Directeur' } }
            @{ id = 'c'; op = 'ContactInstellen'; params = @{ Identity = 'jan@fabrikam.com'; ExternalEmailAddress = '' } }
        )
        ($r | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'b').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'c').status | Should -Not -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'NewContact Piet Extern piet@fabrikam.com piet.extern'
        $global:ExoAanroepen | Should -Contain 'SetContact 22222222-2222-2222-2222-222222222222 Company=Fabrikam Title='
        $global:ExoAanroepen | Should -Contain 'SetMailContact 11111111-1111-1111-1111-111111111111 Jan (Fabrikam)  Hidden=True/Boolean'
        $global:ExoAanroepen | Should -Contain 'SetContact 11111111-1111-1111-1111-111111111111 Company=NULL Title=Directeur'
    }

    It 'gives a mailbox a new primary address, never an empty one (R21)' {
        $r = Voer @(
            @{ id = 'a'; op = 'PostvakInstellen'; params = @{ Identity = 'info@test.be'; WindowsEmailAddress = 'onthaal@test.be' } }
            @{ id = 'b'; op = 'PostvakInstellen'; params = @{ Identity = 'info@test.be'; WindowsEmailAddress = '' } }
        )
        ($r | Where-Object id -eq 'a').status | Should -Be 'Gelukt'
        ($r | Where-Object id -eq 'b').status | Should -Not -Be 'Gelukt'
        $global:ExoAanroepen | Should -Contain 'SetMbxPrimary info@test.be onthaal@test.be'
    }

    It 'reads shared mailboxes with permissions and groups' {
        $r = Voer @(@{ id = 'p'; op = 'LeesPostvakken'; params = @{} })
        $r[0].status | Should -Be 'Gelukt'
        $d = $r[0].data
        $d.Postvakken[0].Smtp | Should -Be 'info@test.be'
        $d.Postvakken[0].DoorsturenNaar | Should -Be 'x@fabrikam.com'
        $d.Postvakken[0].AutoAntwoord | Should -Be 'Enabled'
        @($d.Rechten).Count | Should -Be 3
        @($d.Rechten).Trustee | Should -Contain 'intern@test.be' 
        @($d.Rechten | Where-Object Trustee -eq 'bo@test.be').Recht | Should -Be 'SendAs'
        $d.Groepen[0].ManagedBy | Should -Be 'an|bo'
        $d.Groepen[0].Leden[0].Smtp | Should -Be 'an@test.be'
    }

    It 'reads a few objects again according to their kind, and reports what no longer exists' {
        $r = Voer @(@{ id = 'o'; op = 'LeesObjecten'; params = @{ Adressen = 'rm-a@test.be|info@test.be|sg@test.be|weg@test.be' } })
        $r[0].status | Should -Be 'Gelukt'
        $d = $r[0].data
        @($d.Rooms).Count | Should -Be 1
        $d.Rooms[0].Smtp | Should -Be 'rm-a@test.be'
        @($d.Postvakken).Count | Should -Be 1
        $d.Postvakken[0].Smtp | Should -Be 'info@test.be'
        @($d.Rechten).Count | Should -Be 3
        @($d.Groepen).Count | Should -Be 1
        $d.Groepen[0].Smtp | Should -Be 'sg@test.be'
        @($d.NietGevonden) | Should -Be @('weg@test.be')
    }

    It 'returns empty lists without addresses' {
        $r = Voer @(@{ id = 'o'; op = 'LeesObjecten'; params = @{ Adressen = '' } })
        $r[0].status | Should -Be 'Gelukt'
        @($r[0].data.Rooms).Count | Should -Be 0
        @($r[0].data.Postvakken).Count | Should -Be 0
        @($r[0].data.Groepen).Count | Should -Be 0
    }

    It 'reads the organisation settings with SPF, DKIM and DMARC per domain (R16)' {
        function global:Get-TransportConfig { param($ErrorAction) [pscustomobject]@{ SmtpClientAuthenticationDisabled = $false } }
        function global:Get-CASMailbox { param($ResultSize, $Filter, $ErrorAction) $global:CasFilter = $Filter; @([pscustomobject]@{ PrimarySmtpAddress = 'scanner@test.be' }) }
        function global:Get-HostedOutboundSpamFilterPolicy { param($ErrorAction) @([pscustomobject]@{ Name = 'Default'; AutoForwardingMode = 'On'; IsDefault = $true }) }
        function global:Get-ExternalInOutlook { param($ErrorAction) [pscustomobject]@{ Enabled = $false } }
        function global:Get-AdminAuditLogConfig { param($ErrorAction) [pscustomobject]@{ UnifiedAuditLogIngestionEnabled = $true } }
        function global:Get-DkimSigningConfig { param($Identity, $ErrorAction)
            @([pscustomobject]@{ Domain = 'test.be'; Enabled = $false; Selector1CNAME = 'selector1-test-be._domainkey.test.onmicrosoft.com'; Selector2CNAME = 'selector2-test-be._domainkey.test.onmicrosoft.com' }) }
        function global:Get-AcceptedDomain { param($ErrorAction) @([pscustomobject]@{ DomainName = 'test.be' }, [pscustomobject]@{ DomainName = 'test.onmicrosoft.com' }) }
        function global:Resolve-DnsName { param($Name, $Type, [switch]$DnsOnly, $ErrorAction)
            $global:DnsGevraagd.Add("$Name")
            if ($Name -eq 'test.be') { return @([pscustomobject]@{ Strings = @('v=spf1 include:spf.protection.outlook.com', ' -all') }, [pscustomobject]@{ Strings = @('google-site-verification=x') }) }
            throw 'DNS name does not exist' }
        function global:Get-EOPProtectionPolicyRule { param($Identity, $ErrorAction) @([pscustomobject]@{ Name = 'Standard Preset Security Policy'; State = 'Disabled' }) }
        function global:Get-ATPProtectionPolicyRule { param($Identity, $ErrorAction) throw 'not licensed' }
        $global:DnsGevraagd = [System.Collections.Generic.List[string]]::new()

        $r = Voer @(@{ id = '1'; op = 'LeesOrganisatie'; params = @{} })

        $r[0].status | Should -Be 'Gelukt'
        $d = $r[0].data
        $d.SmtpAuthUit | Should -BeFalse
        @($d.SmtpAuthPostvakken) | Should -Be @('scanner@test.be')
        $global:CasFilter | Should -Be 'SmtpClientAuthenticationDisabled -eq $false'
        $d.Doorsturen[0].Mode | Should -Be 'On'
        $d.ExternLabel | Should -BeFalse
        $d.Auditlog | Should -BeTrue
        $be = @($d.Domeinen | Where-Object { $_.Domain -eq 'test.be' })[0]
        @($be.Spf) | Should -Be @('v=spf1 include:spf.protection.outlook.com -all')
        @($be.Dmarc).Count | Should -Be 0
        $be.DkimEnabled | Should -BeFalse
        $be.Selector1 | Should -Be 'selector1-test-be._domainkey.test.onmicrosoft.com'
        @(@($d.Domeinen | Where-Object { $_.Domain -eq 'test.onmicrosoft.com' })[0].Spf).Count | Should -Be 0
        $global:DnsGevraagd | Should -Not -Contain 'test.onmicrosoft.com'
        $d.Preset.AtpBeschikbaar | Should -BeFalse
        $d.Preset.Eop[0].State | Should -Be 'Disabled'
    }

    It 'changes only the organisation settings it knows, with checked values (R16)' {
        function global:Set-TransportConfig { param($SmtpClientAuthenticationDisabled, $ErrorAction) $global:ExoAanroepen.Add("Transport SmtpOff=$SmtpClientAuthenticationDisabled") }
        function global:Set-CASMailbox { param($Identity, $SmtpClientAuthenticationDisabled, $ErrorAction)
            $v = if ($null -eq $SmtpClientAuthenticationDisabled) { 'NULL' } else { "$SmtpClientAuthenticationDisabled" }
            $global:ExoAanroepen.Add("Cas $Identity SmtpOff=$v") }
        function global:Set-HostedOutboundSpamFilterPolicy { param($Identity, $AutoForwardingMode, $ErrorAction) $global:ExoAanroepen.Add("Fwd $Identity $AutoForwardingMode") }
        function global:Set-ExternalInOutlook { param($Enabled, $ErrorAction) $global:ExoAanroepen.Add("Extern $Enabled") }
        function global:Set-AdminAuditLogConfig { param($UnifiedAuditLogIngestionEnabled, $ErrorAction) $global:ExoAanroepen.Add("Audit $UnifiedAuditLogIngestionEnabled") }
        function global:Get-DkimSigningConfig { param($Identity, $ErrorAction) if ($Identity -eq 'test.be') { [pscustomobject]@{ Domain = 'test.be'; Enabled = $false } } }
        function global:Set-DkimSigningConfig { param($Identity, $Enabled, $ErrorAction) $global:ExoAanroepen.Add("Dkim $Identity $Enabled") }
        function global:New-DkimSigningConfig { param($DomainName, $Enabled, $ErrorAction) $global:ExoAanroepen.Add("NewDkim $DomainName $Enabled") }
        function global:Get-AcceptedDomain { param($ErrorAction) @([pscustomobject]@{ DomainName = 'test.be' }) }
        function global:Get-ATPProtectionPolicyRule { param($Identity, $ErrorAction) $null }
        function global:Set-EOPProtectionPolicyRule { param($Identity, $RecipientDomainIs, $ErrorAction) $global:ExoAanroepen.Add("Eop $Identity $($RecipientDomainIs -join ',')") }
        function global:Enable-EOPProtectionPolicyRule { param($Identity, $Confirm, $ErrorAction) $global:ExoAanroepen.Add("EopOn $Identity") }

        $r = Voer @(
            @{ id = '1'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'SmtpAuth'; Waarde = 'False' } }
            @{ id = '2'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'SmtpAuthPostvak'; Waarde = 'True'; Identity = 'scanner@test.be' } }
            @{ id = '3'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'SmtpAuthPostvak'; Waarde = ''; Identity = 'scanner@test.be' } }
            @{ id = '4'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Doorsturen'; Waarde = 'Off'; Identity = 'Default' } }
            @{ id = '5'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Doorsturen'; Waarde = 'Iedereen'; Identity = 'Default' } }
            @{ id = '6'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'ExternLabel'; Waarde = 'True' } }
            @{ id = '7'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Auditlog'; Waarde = 'True' } }
            @{ id = '8'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Dkim'; Waarde = 'True'; Identity = 'test.be' } }
            @{ id = '9'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Dkim'; Waarde = 'True'; Identity = 'nieuw.be' } }
            @{ id = '10'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Preset'; Waarde = 'True'; Identity = 'Standard Preset Security Policy' } }
            @{ id = '11'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Preset'; Waarde = 'True'; Identity = 'Mijn beleid' } }
            @{ id = '12'; op = 'OrganisatieInstellen'; params = @{ Instelling = 'Iets'; Waarde = 'True' } })

        @($r | ForEach-Object { $_.status }) | Should -Be @('Gelukt', 'Gelukt', 'Gelukt', 'Gelukt', 'Mislukt', 'Gelukt', 'Gelukt', 'Gelukt', 'Gelukt', 'Gelukt', 'Mislukt', 'Mislukt')
        $global:ExoAanroepen | Should -Contain 'Transport SmtpOff=True'
        $global:ExoAanroepen | Should -Contain 'Cas scanner@test.be SmtpOff=False'
        $global:ExoAanroepen | Should -Contain 'Cas scanner@test.be SmtpOff=NULL'
        $global:ExoAanroepen | Should -Contain 'Fwd Default Off'
        $global:ExoAanroepen | Should -Not -Contain 'Fwd Default Iedereen'
        $global:ExoAanroepen | Should -Contain 'Extern True'
        $global:ExoAanroepen | Should -Contain 'Audit True'
        $global:ExoAanroepen | Should -Contain 'Dkim test.be True'
        $global:ExoAanroepen | Should -Contain 'NewDkim nieuw.be True'
        $global:ExoAanroepen | Should -Contain 'Eop Standard Preset Security Policy test.be'
        $global:ExoAanroepen | Should -Contain 'EopOn Standard Preset Security Policy'
    }

    Context 'Aanmelden' {
        BeforeAll {
            # Load only the function, without running the script
            $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Script, [ref]$null, [ref]$null)
            $f = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'New-ExoAanmelding' }, $true)
            . ([scriptblock]::Create($f.Extent.Text))
        }

        It 'turns WAM off when the module knows it (process without a window)' {
            $a = New-ExoAanmelding -Upn 'beheer@test.be' -BeschikbareParameters @('UserPrincipalName', 'ShowBanner', 'DisableWAM')
            $a['DisableWAM'] | Should -BeTrue
            $a['UserPrincipalName'] | Should -Be 'beheer@test.be'
            $a['ShowBanner'] | Should -BeFalse
        }

        It 'uses the token of the app when there is one' {
            $a = New-ExoAanmelding -Upn 'beheer@test.be' -Token 'abc' -BeschikbareParameters @('UserPrincipalName', 'ShowBanner', 'DisableWAM', 'AccessToken')
            $a['AccessToken'] | Should -Be 'abc'
            $a.ContainsKey('DisableWAM') | Should -BeFalse
        }

        It 'leaves out DisableWAM for an older module' {
            $a = New-ExoAanmelding -Upn '' -BeschikbareParameters @('UserPrincipalName', 'ShowBanner')
            $a.ContainsKey('DisableWAM') | Should -BeFalse
            $a.ContainsKey('UserPrincipalName') | Should -BeFalse
        }
    }
}

Describe 'Test-ExoTenant (the module signed in by itself)' {
    BeforeAll {
        $ast = [System.Management.Automation.Language.Parser]::ParseFile($script:Script, [ref]$null, [ref]$null)
        $f = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Test-ExoTenant' }, $true)
        . ([scriptblock]::Create($f.Extent.Text))
        function Get-AcceptedDomain { param($ErrorAction) [pscustomobject]@{ DomainName = 'contoso.com' }, [pscustomobject]@{ DomainName = 'contoso.onmicrosoft.com' } }
        $script:Hier = '11111111-2222-3333-4444-555555555555'
    }

    It 'accepts the tenant of Moss365, by id or by domain' {
        Test-ExoTenant -TenantId $Hier -Verbindingen @([pscustomobject]@{ TenantID = $Hier }) | Should -BeNullOrEmpty
        Test-ExoTenant -TenantId 'Contoso.com' -Verbindingen @() | Should -BeNullOrEmpty
    }

    It 'refuses another tenant, or one it does not know' {
        Test-ExoTenant -TenantId $Hier -Verbindingen @([pscustomobject]@{ TenantID = '99999999-2222-3333-4444-555555555555' }) | Should -Match 'another tenant'
        Test-ExoTenant -TenantId $Hier -Verbindingen @() | Should -Match 'does not say'
        Test-ExoTenant -TenantId 'fabrikam.com' -Verbindingen @() | Should -Match 'another tenant'
    }

    It 'asks nothing when Moss365 gave no tenant (as before)' {
        Test-ExoTenant -TenantId '' -Verbindingen @() | Should -BeNullOrEmpty
    }
}

Describe 'Register-App.ps1' {
    BeforeAll {
        . (Join-Path $PSScriptRoot '..\..\tools\Register-App.ps1')
    }

    It 'finds the id of every requested permission' {
        $sp = [pscustomobject]@{ Oauth2PermissionScopes = @(
                [pscustomobject]@{ Value = 'User.ReadWrite.All'; Id = 'id-1' }
                [pscustomobject]@{ Value = 'Group.ReadWrite.All'; Id = 'id-2' }) }
        $r = @(Get-ScopeIds -GraphSp $sp -Namen 'User.ReadWrite.All', 'Group.ReadWrite.All')
        $r.Count | Should -Be 2
        $r[0].Id | Should -Be 'id-1'
        $r[0].Type | Should -Be 'Scope'
    }

    It 'asks for the permissions up to and including 0.40 at once, and nothing beyond' {
        @($Rechten) | Sort-Object | Should -Be (@(
            'Application.Read.All', 'AuditLog.Read.All', 'Calendars.Read.Shared', 'Directory.Read.All', 'Group.ReadWrite.All',
            'GroupMember.ReadWrite.All', 'OnPremDirectorySynchronization.Read.All', 'Policy.Read.All',
            'Policy.ReadWrite.ConditionalAccess', 'User.ReadWrite.All',
            'UserAuthenticationMethod.ReadWrite.All', 'BitLockerKey.Read.All', 'DeviceLocalCredential.Read.All', 'Device.Read.All', 'Mail.Send',
            'SecurityEvents.Read.All', 'RoleManagement.Read.Directory', 'IdentityRiskyUser.Read.All',
            'DeviceManagementManagedDevices.Read.All', 'Reports.Read.All', 'SharePointTenantSettings.Read.All',
            'ServiceHealth.Read.All', 'ServiceMessage.Read.All',
            'DeviceManagementManagedDevices.PrivilegedOperations.All', 'DeviceManagementManagedDevices.ReadWrite.All',
            'DeviceManagementConfiguration.Read.All') | Sort-Object)
        # No permissions that can do more than needed (e.g. read all mail, or write the whole directory)
        @($Rechten | Where-Object { $_ -in 'Mail.Read', 'Mail.ReadWrite', 'Directory.ReadWrite.All', 'RoleManagement.ReadWrite.Directory' }).Count | Should -Be 0
    }

    It 'asks the permission of a part only when it is turned on, the same as the app (U25, U26)' {
        $OnderdeelRechten['entra-device-cleanup'] | Should -Be @('Directory.AccessAsUser.All')
        $OnderdeelRechten['compliance-policies'] | Should -Be @('DeviceManagementConfiguration.ReadWrite.All')
        $OnderdeelRechten['tenant-policies'] | Should -Be @('Policy.ReadWrite.Authorization', 'Policy.ReadWrite.ConsentRequest')
        $OnderdeelRechten['authentication-methods'] | Should -Be @('Policy.ReadWrite.AuthenticationMethod')
        $OnderdeelRechten['pim'] | Should -Be @('RoleEligibilitySchedule.ReadWrite.Directory', 'RoleAssignmentSchedule.ReadWrite.Directory')
        $OnderdeelRechten['sharepoint-settings'] | Should -Be @('SharePointTenantSettings.ReadWrite.All')
        $OnderdeelRechten['mailbox-export'] | Should -Be @('Mail.Read.Shared', 'Contacts.Read.Shared')
        $code = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\src\Moss365.Core\Setup\PermissionParts.cs') -Raw
        foreach ($k in $OnderdeelRechten.Keys) {
            $code | Should -Match ([regex]::Escape("`"$k`""))
            foreach ($r in $OnderdeelRechten[$k]) { $code | Should -Match ([regex]::Escape("`"$r`"")) }
        }
        $Rechten | Should -Not -Contain 'Directory.AccessAsUser.All'
        . (Join-Path $PSScriptRoot '..\..\tools\Register-App.ps1') -Onderdelen 'compliance-policies'
        $Rechten | Should -Contain 'DeviceManagementConfiguration.ReadWrite.All'
        $Rechten | Should -Not -Contain 'Directory.AccessAsUser.All'
    }

    It 'stops at an unknown permission' {
        { Get-ScopeIds -GraphSp ([pscustomobject]@{ Oauth2PermissionScopes = @() }) -Namen 'Bestaat.Niet' } | Should -Throw '*Bestaat.Niet*'
    }

    It 'creates the five profiles with the same id as the app (0.8)' {
        $code = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\src\Moss365.Core\Permissions\Permissions.cs') -Raw
        @($Profielen).Count | Should -Be 5
        foreach ($p in $Profielen) {
            $code | Should -Match ([regex]::Escape("(""$($p.Waarde)"", Role.$($p.Naam), ""$($p.Groep)"", ""$($p.Id)"")"))
        }
    }

    It 'keeps other app roles and updates the profiles without duplicating them' {
        $bestaand = @(
            [pscustomobject]@{ Id = 'aaaaaaaa-0000-0000-0000-000000000001'; Value = 'Ander.Recht'; DisplayName = 'Ander'; Description = 'x'; IsEnabled = $true; AllowedMemberTypes = @('User') }
            [pscustomobject]@{ Id = $Profielen[0].Id; Value = 'Moss365.Lezer'; DisplayName = 'oud'; Description = 'oud'; IsEnabled = $true; AllowedMemberTypes = @('User') }
        )
        $r = @(Get-AppRollen -Bestaand $bestaand)
        $r.Count | Should -Be 6
        @($r | Where-Object { $_.Id -eq $Profielen[0].Id }).Count | Should -Be 1
        ($r | Where-Object { $_.Id -eq $Profielen[0].Id }).DisplayName | Should -Be 'Moss365 Reader'
        @($r | Where-Object { $_.Value -eq 'Ander.Recht' }).Count | Should -Be 1
    }

    It 'is ASCII only' {
        $pad = Join-Path $PSScriptRoot '..\..\tools\Register-App.ps1'
        @([System.IO.File]::ReadAllBytes($pad) | Where-Object { $_ -gt 127 }).Count | Should -Be 0
    }
}

Describe 'Check.ps1' {
    BeforeAll {
        $script:Controle = Join-Path $PSScriptRoot '..\..\src\Moss365.Connections\Check\Check.ps1'
    }

    It 'is ASCII only (Windows PowerShell 5.1)' {
        foreach ($pad in $script:Controle, (Join-Path $PSScriptRoot '..\..\src\Moss365.Connections\Exchange\Exchange.ps1'),
            (Join-Path $PSScriptRoot '..\..\src\Moss365.Connections\Scripts\Startup.ps1')) {
            @([System.IO.File]::ReadAllBytes($pad) | Where-Object { $_ -gt 127 }).Count | Should -Be 0
        }
    }

    It 'reports the PowerShell version and the modules' {
        $uit = Join-Path $TestDrive 'controle.json'
        & $script:Controle -Uitvoer $uit
        $r = Get-Content -LiteralPath $uit -Raw -Encoding UTF8 | ConvertFrom-Json
        $r.PowerShell | Should -Be "$($PSVersionTable.PSVersion)"
        @($r.Modules).Naam | Should -Contain 'ExchangeOnlineManagement'
        @($r.Modules).Naam | Should -Contain 'ActiveDirectory'
        $r.Installatie | Should -BeNullOrEmpty
    }

    It 'installs only allowed modules' {
        $uit = Join-Path $TestDrive 'installeer.json'
        & $script:Controle -Uitvoer $uit -Installeer 'Iets.Anders'
        (Get-Content -LiteralPath $uit -Raw -Encoding UTF8 | ConvertFrom-Json).Installatie | Should -Match 'not allowed'
    }
}
