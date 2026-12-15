param(
  [Parameter(Mandatory = $true)][int]$Port,
  [string]$Address = 'localhost',
  [string]$Message = ''
)

$ErrorActionPreference = 'Stop'
$socket = New-Object System.Net.WebSockets.ClientWebSocket
try { $socket.ConnectAsync([Uri]"ws://${Address}:$Port", [Threading.CancellationToken]::None).Wait() }
catch { throw "could not connect to ws://${Address}:${Port}: $($_.Exception.GetBaseException().Message)" }

function Send-Message([string]$json) {
  Write-Output ">> $json"
  $bytes = [Text.Encoding]::UTF8.GetBytes($json)
  $segment = New-Object ArraySegment[byte] -ArgumentList (, $bytes)
  $socket.SendAsync($segment, [Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait()
  $buffer = New-Object byte[] 65536
  $text = ''
  do {
    $received = $socket.ReceiveAsync((New-Object ArraySegment[byte] -ArgumentList (, $buffer)), [Threading.CancellationToken]::None).Result
    $text += [Text.Encoding]::UTF8.GetString($buffer, 0, $received.Count)
  } while (-not $received.EndOfMessage)
  Write-Output "<< $text"
  Write-Output ''
}

if ($Message) {
  Send-Message $Message
  $socket.CloseAsync([Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'done', [Threading.CancellationToken]::None).Wait()
  return
}

Send-Message '{"$type":"addSlot","messageId":"1","data":{"id":"SetFromRepro","parent":{"$type":"reference","targetId":"Root"},"name":{"$type":"string","value":"SetFrom Repro"}}}'
Send-Message '{"$type":"addComponent","messageId":"2","containerSlotId":"SetFromRepro","data":{"id":"SetFromRepro_Empty","componentType":"[FrooxEngine]FrooxEngine.ValueArray<int>","members":{"Values":{"$type":"int[]","values":[]}}}}'
Send-Message '{"$type":"addComponent","messageId":"3","containerSlotId":"SetFromRepro","data":{"id":"SetFromRepro_One","componentType":"[FrooxEngine]FrooxEngine.ValueArray<int>","members":{"Values":{"$type":"int[]","values":[7]}}}}'
Send-Message '{"$type":"getComponent","messageId":"4","componentId":"SetFromRepro_Empty"}'
Send-Message '{"$type":"updateComponent","messageId":"5","data":{"id":"SetFromRepro_Empty","members":{"Values":{"$type":"int[]","values":[7]}}}}'
Send-Message '{"$type":"getComponent","messageId":"6","componentId":"SetFromRepro_Empty"}'
Send-Message '{"$type":"removeSlot","messageId":"7","slotId":"SetFromRepro"}'

$socket.CloseAsync([Net.WebSockets.WebSocketCloseStatus]::NormalClosure, 'done', [Threading.CancellationToken]::None).Wait()
