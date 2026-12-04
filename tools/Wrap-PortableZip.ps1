param(
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $Destination
)

$ErrorActionPreference = 'Stop'
$inputZip = [IO.Compression.ZipFile]::OpenRead($Source)
try {
    $outputZip = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $inputZip.Entries) {
            $wrapped = $outputZip.CreateEntry("Scriptora Pony/$($entry.FullName)")
            $wrapped.LastWriteTime = $entry.LastWriteTime
            if (!$entry.Name) { continue }
            $inputStream = $entry.Open()
            try {
                $outputStream = $wrapped.Open()
                try { $inputStream.CopyTo($outputStream) }
                finally { $outputStream.Dispose() }
            }
            finally { $inputStream.Dispose() }
        }
    }
    finally { $outputZip.Dispose() }
}
finally { $inputZip.Dispose() }
