param(
    [string] $Address = '127.0.0.1',
    [ValidateRange(1,65535)][int] $QueryPort = 27016,
    [ValidateRange(1,600)][int] $TimeoutSeconds = 90
)
$ErrorActionPreference = 'Stop'
# A2S_INFO supports the challenge response as well as a direct info response.
function Read-ServerString([System.IO.BinaryReader] $Reader) {
    $bytes = [Collections.Generic.List[byte]]::new()
    while (($b=$Reader.ReadByte()) -ne 0) { $bytes.Add($b) }
    return [Text.Encoding]::UTF8.GetString($bytes.ToArray())
}
$client = [Net.Sockets.UdpClient]::new()
try {
    $client.Connect($Address, $QueryPort)
    $client.Client.ReceiveTimeout = 1400
    $peer = [Net.IPEndPoint]::new([Net.IPAddress]::Any, 0)
    [byte[]]$query = @(255,255,255,255,84) + [Text.Encoding]::ASCII.GetBytes('Source Engine Query') + @(0)
    $until = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        try {
            $request = $query
            for ($attempt = 0; $attempt -lt 2; $attempt++) {
                [void]$client.Send($request, $request.Length)
                $response = $client.Receive([ref]$peer)
                if ($response.Length -lt 6 -or [BitConverter]::ToInt32($response,0) -ne -1) {throw 'Invalid A2S header'}
                if ($response[4] -eq 65 -and $response.Length -ge 9) {
                    [byte[]]$request = $query + $response[5..8]
                    continue
                }
                if ($response[4] -ne 73) {throw 'Unexpected A2S response'}
                $reader = [IO.BinaryReader]::new([IO.MemoryStream]::new($response))
                try {
                    $reader.BaseStream.Position = 6
                    $result = [PSCustomObject]@{
                        Address = $peer.ToString()
                        Server = Read-ServerString $reader
                        Map = Read-ServerString $reader
                        Folder = Read-ServerString $reader
                        Game = Read-ServerString $reader
                        AppIdLow16 = $reader.ReadUInt16()
                        Players = $reader.ReadByte()
                        MaxPlayers = $reader.ReadByte()
                        Bots = $reader.ReadByte()
                        Type = [char]$reader.ReadByte()
                        Platform = [char]$reader.ReadByte()
                        Password = [bool]$reader.ReadByte()
                        VAC = [bool]$reader.ReadByte()
                        Version = Read-ServerString $reader
                    }
                    if ($result.AppIdLow16 -ne (632360 -band 65535)) { throw 'Query port belongs to a different game.' }
                    return $result
                } finally { $reader.Dispose() }
            }
        } catch [Net.Sockets.SocketException] { }
        Start-Sleep -Milliseconds 800
    } while ([DateTime]::UtcNow -lt $until)
    throw "No Risk of Rain 2 query reply from $Address on UDP $QueryPort in $TimeoutSeconds seconds."
} finally { $client.Dispose() }
