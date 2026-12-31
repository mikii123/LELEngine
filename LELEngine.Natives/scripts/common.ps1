# Shared by build-windows.ps1 and pack.ps1.

# versions.env as an object: a property per line KEY=value.
function Read-Versions([string]$path) {
	$values = @{}
	foreach ($line in Get-Content $path) {
		if ($line -match '^([A-Z0-9_]+)=(.*)$') { $values[$Matches[1]] = $Matches[2].Trim() }
	}
	[pscustomobject]$values
}

# Runs a program; an exit code other than 0 is an error.
function Invoke-Tool([string]$program, [string[]]$arguments) {
	& $program @arguments
	if ($LASTEXITCODE -ne 0) { throw "$program $($arguments -join ' ') failed with exit code $LASTEXITCODE." }
}

# Downloads an archive once, checks its SHA-256 and unpacks it into a folder of its own; returns that folder.
function Get-Archive([string]$url, [string]$sha256, [string]$cache) {
	$file = Join-Path $cache ([IO.Path]::GetFileName($url))
	if (-not (Test-Path $file)) { Invoke-WebRequest -UseBasicParsing $url -OutFile $file }
	$actual = (Get-FileHash $file -Algorithm SHA256).Hash
	if ($actual -ne $sha256) { Remove-Item $file; throw "$url has SHA-256 $actual, versions.env says $sha256." }
	$folder = Join-Path $cache $sha256.Substring(0, 12)
	if (-not (Test-Path $folder)) { Expand-Archive $file $folder }
	$folder
}

# Checks out one commit of a repository (files as they are in git, no line ending conversion); returns its folder.
function Get-Source([string]$name, [string]$url, [string]$commit, [string]$root) {
	$folder = Join-Path $root "$name-$($commit.Substring(0, 12))"
	if (-not (Test-Path (Join-Path $folder '.git'))) {
		Invoke-Tool git @('init', '-q', $folder)
		Invoke-Tool git @('-C', $folder, 'config', 'core.autocrlf', 'false')
		Invoke-Tool git @('-C', $folder, 'config', 'advice.detachedHead', 'false')
	}
	$head = git -C $folder rev-parse -q --verify HEAD 2>$null
	if ($head -ne $commit) {
		Invoke-Tool git @('-C', $folder, 'fetch', '-q', '--depth', '1', $url, $commit)
		Invoke-Tool git @('-C', $folder, 'checkout', '-q', 'FETCH_HEAD')
	}
	if ((git -C $folder rev-parse HEAD) -ne $commit) { throw "$folder is not at $commit." }
	$folder
}
