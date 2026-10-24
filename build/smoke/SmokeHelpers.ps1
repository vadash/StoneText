<#
.SYNOPSIS
    Harness-scope helpers shared by parent and worker modes: application launch and
    configuration, fixtures, containment, and staging.
#>

function Read-Log {
    param([string]$Path)
    if (Test-Path $Path) {
        $content = Get-Content $Path -Raw -ErrorAction SilentlyContinue
        if ($null -eq $content) { return '' }
        return $content.Trim()
    }
    return ''
}

function Test-LockHeld {
    param([string]$DataRoot)
    try {
        $stream = [System.IO.File]::Open((Join-Path $DataRoot '.stonetext.lock'), 'Open', 'ReadWrite', 'None')
        $stream.Dispose()
        return $false
    } catch [System.IO.FileNotFoundException] {
        return $false
    } catch [System.IO.IOException] {
        return $true
    }
}

$runtimeIsolation = @{
    'DOTNET_ROOT' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_ROOT_X86' = 'C:\nonexistent-stonetext-runtime'
    'DOTNET_MULTILEVEL_LOOKUP' = '0'
}

function Write-AppConfig {
    param([string]$AppDir, [string]$DataRoot)
    @"
{
  "schema_version": 1,
  "data_root": "$($DataRoot.Replace('\', '/'))",
  "edge": { "concurrency": 2 },
  "export": { "concurrency": 4, "bitrate_bps": 48000, "compression_level": 7 }
}
"@ | Set-Content -Path (Join-Path $AppDir 'config.json') -Encoding UTF8
}

function Start-StoneText {
    param([string]$DesktopName, [string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$Arguments = '', [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    # The harness redirects HF_HOME/HF_HUB_CACHE into its own cache root for the build tools.
    # The launched product must not inherit that: its bundled BookNLP worker selects the pinned
    # Hugging Face snapshot from the application folder through HF_HOME, and an inherited
    # HF_HUB_CACHE would override it with the (possibly empty) build cache and fail offline.
    $toolingHfHome = $env:HF_HOME
    $toolingHfHubCache = $env:HF_HUB_CACHE
    Remove-Item env:HF_HOME, env:HF_HUB_CACHE -ErrorAction SilentlyContinue
    try {
        $handles = [StoneTextSmoke.Launcher]::StartOnDesktop(
            $DesktopName,
            (Join-Path $AppDir 'StoneText.exe'),
            $Arguments,
            $WorkingDirectory,
            (Join-Path $evidenceDir "$Tag.stdout.log"),
            (Join-Path $evidenceDir "$Tag.stderr.log"))
    } finally {
        if ($null -ne $toolingHfHome) { $env:HF_HOME = $toolingHfHome }
        if ($null -ne $toolingHfHubCache) { $env:HF_HUB_CACHE = $toolingHfHubCache }
    }
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

function Stop-App {
    param([hashtable]$App)
    [StoneTextSmoke.Launcher]::Kill($App.Handle)
    [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
        -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
        -Description "application process $($App.Pid) to exit after kill")
    [StoneTextSmoke.Launcher]::Close($App.Handle)
}

function Wait-Exit {
    param([hashtable]$App, [int]$TimeoutSeconds)
    return Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds $TimeoutSeconds -Optional `
        -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($App.Handle) } `
        -Description "application process $($App.Pid) to exit"
}

function New-FixtureEpub {
    param([string]$Path)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $Path) { Remove-Item $Path -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($Path, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $addEntry = {
            param([string]$Name, [string]$Content)
            $entry = $zip.CreateEntry($Name)
            $writer = New-Object System.IO.StreamWriter($entry.Open())
            $writer.Write($Content)
            $writer.Dispose()
        }
        & $addEntry 'mimetype' 'application/epub+zip'
        & $addEntry 'META-INF/container.xml' '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
        $items = ''
        foreach ($index in 1..12) {
            $id = 'itemch{0:d2}xhtml' -f $index
            $href = 'Text/ch{0:d2}.xhtml' -f $index
            $items += "<item id=`"$id`" href=`"$href`" media-type=`"application/xhtml+xml`"/>"
        }
        $refs = ''
        foreach ($index in 12..1) {
            $id = 'itemch{0:d2}xhtml' -f $index
            $refs += "<itemref idref=`"$id`"/>"
        }
        & $addEntry 'OEBPS/content.opf' "<?xml version=`"1.0`" encoding=`"utf-8`"?><package xmlns=`"http://www.idpf.org/2007/opf`" version=`"3.0`" unique-identifier=`"bookid`"><metadata xmlns:dc=`"http://purl.org/dc/elements/1.1/`"><dc:identifier id=`"bookid`">urn:uuid:00000000-0000-0000-0000-000000000002</dc:identifier><dc:title>Smoke Fixture</dc:title><dc:language>en</dc:language></metadata><manifest>$items<item id=`"ncx`" href=`"toc.ncx`" media-type=`"application/x-dtbncx+xml`"/></manifest><spine toc=`"ncx`">$refs</spine></package>"
        foreach ($index in 1..12) {
            $name = 'OEBPS/Text/ch{0:d2}.xhtml' -f $index
            & $addEntry $name "<?xml version=`"1.0`" encoding=`"utf-8`"?><html xmlns=`"http://www.w3.org/1999/xhtml`"><head><title>Ignored Title</title></head><body><h1>Ignored Heading</h1><p>Chapter $index body text.</p></body></html>"
        }
    } finally {
        $zip.Dispose()
    }
}

# ---------------- Contained-network analysis helpers. ----------------

# Mechanism: a no-capability AppContainer. Any process in the container gets a kernel token
# without network capability SIDs, so outbound socket connections fail with WSAEACCES — enforced
# by the OS network stack for that process tree, not by an environment variable, proxy, or
# firewall rule. The profile is per-user state created for the smoke and deleted afterwards.

$script:containerName = 'stonetext.smoke.netblock'

$socketProbeSource = @'
import json, os, socket, sys

mode = sys.argv[1]
results = {"mode": mode, "pid": os.getpid(), "probes": []}


def probe(name, action):
    try:
        action()
        results["probes"].append({"probe": name, "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": name,
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })


def raw_ip():
    sock = socket.socket()
    sock.settimeout(8)
    sock.connect(("8.8.8.8", 53))
    sock.close()


def by_name():
    sock = socket.create_connection(("huggingface.co", 443), timeout=8)
    sock.close()


probe("tcp-8.8.8.8:53 (raw IP, no DNS)", raw_ip)
probe("tcp-huggingface.co:443", by_name)

if mode == "in":
    # The real library request path BookNLP would take if it tried to fetch anything.
    for name in ("HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE", "HF_DATASETS_OFFLINE"):
        os.environ.pop(name, None)
    try:
        from huggingface_hub import hf_hub_download
        hf_hub_download("hf-internal-testing/tiny-random-bert", "config.json")
        results["probes"].append({"probe": "hf_hub_download(config.json)", "connected": True})
    except OSError as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })
    except Exception as error:
        results["probes"].append({
            "probe": "hf_hub_download(config.json)",
            "connected": False,
            "error": "%s: %s" % (type(error).__name__, error),
        })

print(json.dumps(results))
'@

$versionsProbeSource = @'
import json, sys
import importlib.metadata as metadata
import torch, transformers, tokenizers, spacy, thinc, booknlp
info = {
    "python": sys.version.split()[0],
    "torch": torch.__version__,
    "transformers": transformers.__version__,
    "tokenizers": tokenizers.__version__,
    "spacy": spacy.__version__,
    "thinc": thinc.__version__,
    "booknlp": metadata.version("booknlp"),
    "torch_default_num_threads": torch.get_num_threads(),
}
print(json.dumps(info))
'@

# Mirrors workers/booknlp/worker.py apply_thread_policy(): env exists before torch loads,
# intra-op 4 and inter-op 1 are set before any model work.
$policyProbeSource = @'
import json, os
for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS"):
    os.environ.setdefault(name, "4")
import torch
torch.set_num_threads(4)
torch.set_num_interop_threads(1)
info = {
    "env": {name: os.environ.get(name) for name in ("OMP_NUM_THREADS", "MKL_NUM_THREADS", "OPENBLAS_NUM_THREADS")},
    "parallel_info": torch.__config__.parallel_info(),
}
print(json.dumps(info))
'@

function Invoke-RuntimeProbe {
    param([string]$RuntimeDir, [string]$Script, [string]$ScriptName, [hashtable]$Environment = @{})
    $probeFile = Join-Path $smokeTemp "probe-$ScriptName-$PID.py"
    Set-Content -Path $probeFile -Value $Script -Encoding UTF8
    foreach ($key in $Environment.Keys) { Set-Item -Path "env:$key" -Value $Environment[$key] }
    try {
        $result = Invoke-TreeProcess -FilePath (Join-Path $RuntimeDir 'python.exe') `
            -ArgumentList @($probeFile) -DeadlineSeconds 600 `
            -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        if ($result.ExitCode -ne 0 -or -not $result.StdOut) {
            throw "runtime probe '$ScriptName' failed (exit $($result.ExitCode)): $(Read-Log "$probeFile.err")"
        }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
        return ($lastLine | ConvertFrom-Json)
    } finally {
        foreach ($key in $Environment.Keys) { Remove-Item "env:$key" -ErrorAction SilentlyContinue }
    }
}

function Invoke-SocketProbe {
    # in: inside the no-capability AppContainer (denied). out: caller context (control).
    param([string]$AppDir, [string]$Mode)
    $runtime = Join-Path $AppDir 'runtime/booknlp'
    $probeFile = Join-Path $smokeTemp "socket-probe-$Mode-$PID.py"
    Set-Content -Path $probeFile -Value $socketProbeSource -Encoding UTF8
    $lastLine = $null
    if ($Mode -eq 'out') {
        $env:HF_HOME = Join-Path $SmokeRoot 'cache/hf-control'
        try {
            $result = Invoke-TreeProcess -FilePath (Join-Path $runtime 'python.exe') `
                -ArgumentList @($probeFile, 'out') -DeadlineSeconds 600 `
                -StdoutFile "$probeFile.out" -StderrFile "$probeFile.err"
        } finally {
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        if ($result.ExitCode -ne 0) { throw "socket probe out failed: $(Read-Log "$probeFile.err")" }
        $lastLine = ($result.StdOut.TrimEnd() -split "`r?`n") | Select-Object -Last 1
    } else {
        # The containerized interpreter inherits this environment: point its HF cache inside the
        # granted smoke temp so a denial can only come from the network block, never from a
        # missing write location.
        $env:HF_HOME = Join-Path $smokeTemp "hf-in-$PID"
        New-Item -ItemType Directory -Force -Path $env:HF_HOME | Out-Null
        $handles = [StoneTextSmoke.Container]::StartInContainer(
            $script:containerName,
            (Join-Path $runtime 'python.exe'),
            "`"$probeFile`" in",
            $SmokeRoot,
            "$probeFile.out.log", "$probeFile.err.log", '')
        try {
            $exitCode = Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 120 -Optional `
                -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                -Description 'the in-container socket probe to exit'
            if ($null -eq $exitCode) {
                # Deadline expired: the owned containerized probe is terminated and reaped BEFORE
                # its handle closes, and the timeout is a named failure, never a result.
                [StoneTextSmoke.Launcher]::Kill($handles[0])
                [void](Wait-UiaProcessClosed -Driver $driver -TimeoutSeconds 10 -Optional `
                    -ExitCodeProbe { [StoneTextSmoke.Launcher]::ExitCode($handles[0]) } `
                    -Description 'the terminated in-container socket probe to be reaped')
                throw 'in-container socket probe exceeded its 120s deadline and was terminated.'
            }
            if ($exitCode -ne 0) { throw "socket probe in failed (exit $exitCode): $(Read-Log "$probeFile.err.log")" }
        } finally {
            [StoneTextSmoke.Launcher]::Close($handles[0])
            Remove-Item env:HF_HOME -ErrorAction SilentlyContinue
        }
        $lines = @(Get-Content "$probeFile.out.log" -ErrorAction SilentlyContinue)
        if (-not $lines) { throw "in-container socket probe produced no output: $(Read-Log "$probeFile.err.log")" }
        $lastLine = $lines | Select-Object -Last 1
    }
    return ($lastLine | ConvertFrom-Json)
}

function Grant-ContainerAccess {
    param([string]$Sid, [string[]]$Paths)
    foreach ($path in $Paths) {
        $result = Invoke-TreeProcess -FilePath 'icacls.exe' `
            -ArgumentList @($path, '/grant', "*${Sid}:(OI)(CI)M") -DeadlineSeconds 120
        if ($result.ExitCode -ne 0) {
            $detail = (($result.StdOut, $result.StdErr) -join ' ').Trim()
            throw "icacls grant failed for ${path}: $detail"
        }
    }
}

function Start-StoneTextInContainer {
    param([string]$AppDir, [string]$DataRoot, [string]$Tag, [string]$WorkingDirectory = '')
    Write-AppConfig -AppDir $AppDir -DataRoot $DataRoot
    if (-not $WorkingDirectory) { $WorkingDirectory = $DataRoot }
    $handles = [StoneTextSmoke.Container]::StartInContainer(
        $script:containerName,
        (Join-Path $AppDir 'StoneText.exe'),
        '',
        $WorkingDirectory,
        (Join-Path $evidenceDir "$Tag.stdout.log"),
        (Join-Path $evidenceDir "$Tag.stderr.log"), '')
    $script:smokePids += [int]$handles[1]
    return @{ Handle = $handles[0]; Pid = [int]$handles[1]; Tag = $Tag }
}

# The representative book: Project Gutenberg #11, Alice's Adventures in Wonderland (public
# domain), pinned by SHA-256. The analysis smoke runs tome 1 (chapters 1-2, ~4.3k words of real
# dialogue) so the big-model run stays under ten minutes; the source is still validated whole.
$script:wholeBook = @{
    url = 'https://www.gutenberg.org/cache/epub/11/pg11.txt'
    title = "Alice's Adventures in Wonderland"
    sha256 = '01b38ea4c710a84bc18d0bd41271a5a1a92b94e97b2812f4dece97d4a694725e'
    bytes = 174311
    sourceChapters = 12
    tomeChapters = 2
}

function New-WholeBookEpub {
    param([string]$BookDir, [string]$LaunchDir)
    New-Item -ItemType Directory -Force -Path $BookDir, $LaunchDir | Out-Null
    $textFile = Join-Path $BookDir 'alice-pg11.txt'
    if (-not (Test-Path $textFile)) {
        # --max-time is the supplementary in-tool limit; the shared runner owns the hard deadline.
        $curl = Invoke-TreeProcess -FilePath 'curl.exe' `
            -ArgumentList @('-L', '--fail', '--silent', '--show-error', '--max-time', '300', '-o', "$textFile.part", $script:wholeBook.url) `
            -WorkingDirectory $BookDir -DeadlineSeconds 330
        if ($curl.ExitCode -ne 0) { throw "whole-book source download failed with curl exit $($curl.ExitCode)." }
        Move-Item "$textFile.part" $textFile
    }
    $hash = Get-BuildSha256 $textFile
    if ($hash -ne $script:wholeBook.sha256) {
        throw "whole-book source hash mismatch: got $hash, pinned $($script:wholeBook.sha256)."
    }
    if ((Get-Item $textFile).Length -ne $script:wholeBook.bytes) {
        throw "whole-book source size mismatch."
    }

    $text = [System.IO.File]::ReadAllText($textFile)
    $start = $text.IndexOf('*** START OF THE PROJECT GUTENBERG EBOOK')
    $end = $text.IndexOf('*** END OF THE PROJECT GUTENBERG EBOOK')
    if ($start -lt 0 -or $end -lt 0) { throw 'whole-book source lacks the Gutenberg markers.' }
    $text = $text.Substring($start, $end - $start)
    # $text is now the truncated body: chapter indices are relative to it, so the final
    # chapter's end is the body length, not the (pre-truncation) END-marker index.
    $end = $text.Length
    $matches = [regex]::Matches($text, '(?m)^CHAPTER\s+[IVXLC]+\.\s*$')
    if ($matches.Count -ne $script:wholeBook.sourceChapters) {
        throw "expected $($script:wholeBook.sourceChapters) chapter headers, found $($matches.Count)."
    }

    $chapterTexts = @()
    for ($index = 0; $index -lt $matches.Count; $index++) {
        $chapterStart = $matches[$index].Index + $matches[$index].Length
        $chapterEnd = if ($index -lt $matches.Count - 1) { $matches[$index + 1].Index } else { $end }
        # Skip the header line and the chapter title: the paragraph list is the chapter body.
        $body = $text.Substring($chapterStart, $chapterEnd - $chapterStart).Trim()
        $body = $body -replace '(?s)^[^\r\n]*\r?\n', ''  # drop the title line under the header
        $chapterTexts += $body.Trim()
    }

    # Tome 1: the first $tomeChapters chapters are the analysis payload, minutes-scale on the
    # big model. The tome boundary is recorded in the evidence.
    $chapterTexts = $chapterTexts[0..($script:wholeBook.tomeChapters - 1)]

    $epubPath = Join-Path $LaunchDir 'alice-tome1.epub'
    New-EpubFromChapters -EpubPath $epubPath -Title 'Alice''s Adventures in Wonderland' `
        -Identifier 'urn:uuid:c64a5eba-2f70-4f42-a3e1-alice0000011' -ChapterBodies $chapterTexts
    return [ordered]@{
        source = $script:wholeBook.url
        title = $script:wholeBook.title
        provenance = 'Project Gutenberg ebook #11, public domain; source validated whole, analysis payload is tome 1'
        tome = "chapters 1-$($script:wholeBook.tomeChapters) (minutes-scale analysis run)"
        sourceChapters = $script:wholeBook.sourceChapters
        sourceSha256 = $script:wholeBook.sha256
        sourceBytes = $script:wholeBook.bytes
        chapters = $chapterTexts.Count
        words = ([regex]::Matches(($chapterTexts -join ' '), '\S+')).Count
        epub = $epubPath
        epubBytes = (Get-Item $epubPath).Length
        epubSha256 = Get-BuildSha256 $epubPath
        excludedChapterProbe = ((($chapterTexts[1] -split "(\r?\n){2,}") | Where-Object { $_ -and $_ -notmatch '^\r?\n+$' } | Select-Object -First 1) -replace '\s+', ' ').Trim().Substring(0, 60)
    }
}

# Shared EPUB packaging for the smoke books: OPF v3 with one XHTML chapter per entry,
# byte-shaped exactly like the packaging New-WholeBookEpub inlined before the casting
# scenarios shared it.
function New-EpubFromChapters {
    param([string]$EpubPath, [string]$Title, [string]$Identifier, [string[]]$ChapterBodies)
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $EpubPath) { Remove-Item $EpubPath -Force }
    $zip = [System.IO.Compression.ZipFile]::Open($EpubPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        $addEntry = {
            param([string]$Name, [string]$Content)
            $entry = $zip.CreateEntry($Name)
            $writer = New-Object System.IO.StreamWriter($entry.Open(), (New-Object System.Text.UTF8Encoding($false)))
            $writer.Write($Content)
            $writer.Dispose()
        }
        function ConvertTo-Xhtml([string]$ChapterTitle, [string]$Body) {
            $paragraphs = ($Body -split "(\r?\n){2,}") | Where-Object { $_ -and $_ -notmatch '^\r?\n+$' } | ForEach-Object {
                $escaped = [System.Security.SecurityElement]::Escape($_.Trim())
                "<p>$escaped</p>"
            }
            "<?xml version=`"1.0`" encoding=`"utf-8`"?><html xmlns=`"http://www.w3.org/1999/xhtml`"><head><title>$([System.Security.SecurityElement]::Escape($ChapterTitle))</title></head><body><h1>$([System.Security.SecurityElement]::Escape($ChapterTitle))</h1>$([string]::Join("`n", $paragraphs))</body></html>"
        }
        & $addEntry 'mimetype' 'application/epub+zip'
        & $addEntry 'META-INF/container.xml' '<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>'
        $items = ''
        foreach ($index in 1..$ChapterBodies.Count) {
            $items += "<item id=`"itemch{0:d2}xhtml`" href=`"Text/ch{0:d2}.xhtml`" media-type=`"application/xhtml+xml`"/>" -f $index
        }
        $refs = ''
        foreach ($index in 1..$ChapterBodies.Count) { $refs += "<itemref idref=`"itemch{0:d2}xhtml`"/>" -f $index }
        & $addEntry 'OEBPS/content.opf' "<?xml version=`"1.0`" encoding=`"utf-8`"?><package xmlns=`"http://www.idpf.org/2007/opf`" version=`"3.0`" unique-identifier=`"bookid`"><metadata xmlns:dc=`"http://purl.org/dc/elements/1.1/`"><dc:identifier id=`"bookid`">$Identifier</dc:identifier><dc:title>$Title</dc:title><dc:language>en</dc:language></metadata><manifest>$items<item id=`"ncx`" href=`"toc.ncx`" media-type=`"application/x-dtbncx+xml`"/></manifest><spine toc=`"ncx`">$refs</spine></package>"
        foreach ($index in 1..$ChapterBodies.Count) {
            $name = 'OEBPS/Text/ch{0:d2}.xhtml' -f $index
            & $addEntry $name (ConvertTo-Xhtml "Chapter $index" $ChapterBodies[$index - 1])
        }
    } finally {
        $zip.Dispose()
    }
    return $EpubPath
}

function New-CastingAutomaticEpub {
    # Tiny dialogue-heavy book engineered for known adjacency: chapter 1 alternates two named
    # characters through both attribution orders ("X said, "…"" and "…," X said."), so the
    # proximity graph is a dense edge; chapter 2 keeps the pair and adds an unattributed quote
    # and a pure narration sentence, both sandwiched between their attributed lines. No other
    # plausible character entity is name-dropped, so the ranked cast stays completable from
    # the fixture catalog while the real offline BookNLP analysis stays minutes-scale.
    param([string]$BookDir, [string]$LaunchDir)
    New-Item -ItemType Directory -Force -Path $BookDir, $LaunchDir | Out-Null
    $chapter1 = (@(
        'Ella said, "The tide came in early this morning."',
        '"Then we launch before dawn," Marcus said.',
        'Ella said, "The nets are still drying on the pier."',
        '"We will fetch them together," Marcus said.',
        'Ella said, "The wind will rise before noon."',
        '"The forecast always scares the calm water," Marcus said.',
        'Ella said, "Promise me the boat stays close to shore."',
        '"It stays close to shore," Marcus said.'
    ) -join "`n`n")
    $chapter2 = (@(
        'Ella said, "The storm missed the cove entirely."',
        '"The storm missed nothing," Marcus said.',
        '"The gulls are louder than the rain ever was."',
        'Ella laughed and shook the salt from her hair, and the morning felt ordinary again.',
        '"Ordinary is a gift after a storm," Ella said.',
        '"Then let us keep the whole day," Marcus said.'
    ) -join "`n`n")
    $epubPath = Join-Path $LaunchDir 'casting-automatic.epub'
    New-EpubFromChapters -EpubPath $epubPath -Title 'The Harbor Light' `
        -Identifier 'urn:uuid:0c45e1a2-7d30-4f5e-9a6b-c4a7aa021021' -ChapterBodies @($chapter1, $chapter2)
    return [ordered]@{
        source = 'engineered dialogue fixture written by this scenario (no download)'
        title = 'The Harbor Light'
        provenance = 'synthetic two-character dialogue engineered for known adjacency: alternating attributed exchanges, one unattributed quote, one narration sentence between quotes'
        characters = 'Ella, Marcus'
        chapters = 2
        words = ([regex]::Matches(($chapter1 + ' ' + $chapter2), '\S+')).Count
        epub = $epubPath
        epubBytes = (Get-Item $epubPath).Length
        epubSha256 = Get-BuildSha256 $epubPath
    }
}

function Install-FixtureEdgeWorker {
    # Shared by the CastingManual and CastingAutomatic scenarios: the deterministic fixture
    # edge worker is staged OVER the bundle's real worker script because the app hardcodes
    # that path and has no provider override seam. The scenario's catalog is therefore the
    # deterministic fixture, never the live Edge service. Returns the per-spawn control-file
    # path: the app launches the worker with no arguments, so a file read at each one-shot
    # spawn is the minimal deterministic way to flip catalog-ok / catalog-outage mid-session.
    # Test infrastructure only; product code untouched.
    param([string]$AppDir)
    $edgeWorkerDir = Join-Path $AppDir 'workers/edge'
    $fixtureWorkerSource = Join-Path $repo 'tests/fixtures/workers/edge_fixture_worker.py'
    if (-not (Test-Path $fixtureWorkerSource)) { throw "fixture worker missing: $fixtureWorkerSource" }
    Copy-Item $fixtureWorkerSource (Join-Path $edgeWorkerDir 'edge_fixture_worker.py') -Force
    @'
"""Smoke-only dispatcher over the deterministic fixture edge worker.

Staged by the casting smoke scenarios (CastingManual, CastingAutomatic) in place of the
production worker script: the application launches the worker with no arguments, so a mode
control file read at each one-shot spawn is the deterministic catalog-ok / catalog-outage
switch.
"""
import os
import runpy
import sys

_here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, _here)
with open(os.path.join(_here, "smoke-mode.txt"), "r", encoding="ascii") as _handle:
    _mode = _handle.read().strip() or "catalog-ok"
print("fixture edge worker dispatcher: mode %s" % _mode, file=sys.stderr, flush=True)
sys.argv = [sys.argv[0], "--mode", _mode]
runpy.run_path(os.path.join(_here, "edge_fixture_worker.py"), run_name="__main__")
'@ | Set-Content -Path (Join-Path $edgeWorkerDir 'worker.py') -Encoding Ascii
    $modeFile = Join-Path $edgeWorkerDir 'smoke-mode.txt'
    Set-Content -Path $modeFile -Value 'catalog-ok' -Encoding Ascii
    return $modeFile
}

function Get-WorkerPythonPids {
    # Live python.exe processes whose command line points into the given application directory.
    param([string]$AppDir)
    $prefix = $AppDir.TrimEnd('\').ToLowerInvariant()
    $pids = @()
    foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'")) {
        if ($process.CommandLine -and $process.CommandLine.ToLowerInvariant().Contains($prefix)) {
            $pids += [int]$process.ProcessId
        }
    }
    return $pids
}
