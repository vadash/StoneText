@{
    # One settings file for both halves of the gate: Invoke-Formatter uses the rules below to
    # write the layout, and Invoke-ScriptAnalyzer reports the same findings on the result. The
    # curated rule set and the exclusions carry the reasons this repository departs from the
    # PowerShell team's defaults; every one of them is a decision, not an oversight.
    ExcludeRules = @(
        # Build output is this repository's interface: the harness prints its progress and its
        # failure text to the console the operator is watching. Write-Host is the cmdlet for that.
        'PSAvoidUsingWriteHost'

        # The singular-noun rule targets exported module commands. These scripts are entry
        # points and internal helpers called by name, where a plural name reads correctly
        # ("Get-IncludedChapters" returns chapters).
        'PSUseSingularNouns'

        # Nothing here has -WhatIf/-Confirm: an entry point either runs or it does not, and the
        # smoke and build scripts mutate the work root by design. ShouldProcess would add a
        # parameter no caller passes.
        'PSUseShouldProcessForStateChangingFunctions'

        # A byte-order mark is what Windows PowerShell 5.1 needed to read non-ASCII UTF-8; the
        # tree runs on PowerShell 7, which decodes UTF-8 without one, and the formatter strips a
        # mark so every file stays byte-comparable against the git index.
        'PSUseBOMForUnicodeEncodedFile'

        # The rule cannot see through splatting or a scriptblock that reads a parameter from its
        # enclosing scope, so it reports parameters that are used (ContainmentProbe's $Before and
        # $After reach the area functions through & with splatted arguments). A guard whose
        # false positives outnumber its true ones trains the reader to ignore it.
        'PSReviewUnusedParameter'
    )

    Rules        = @{
        # Open brace on the same line as its statement, as the C# in this repository does.
        PSPlaceOpenBrace           = @{
            Enable             = $true
            OnSameLine         = $true
            NewLineAfter       = $true
            IgnoreOneLineBlock = $true
        }

        # Close brace on its own line, with the exception of the one-line block the reviewer
        # reads as a unit: try { ... } catch [SystemException] { }.
        PSPlaceCloseBrace          = @{
            Enable             = $true
            NewLineAfter       = $false
            IgnoreOneLineBlock = $true
            NoEmptyLineBefore  = $false
        }

        PSUseConsistentIndentation = @{
            Enable              = $true
            Kind                = 'space'
            PipelineIndentation = 'IncreaseIndentationForFirstPipeline'
            IndentationSize     = 4
        }

        PSUseConsistentWhitespace  = @{
            Enable                                  = $true
            CheckInnerBrace                         = $true
            CheckOpenBrace                          = $true
            CheckOpenParen                          = $true
            CheckOperator                           = $true
            CheckPipe                               = $true
            CheckPipeForRedundantWhitespace         = $false
            CheckSeparator                          = $true
            CheckParameter                          = $false
            IgnoreAssignmentOperatorInsideHashTable = $true
        }

        # Hashtable alignment is what makes a record literal readable as a table: the pin
        # manifests and the bundle layout tables depend on it.
        PSAlignAssignmentStatement = @{
            Enable         = $true
            CheckHashtable = $true
        }

        PSUseCorrectCasing         = @{
            Enable = $true
        }

        # The build tree runs on PowerShell 7.4 or later only; build/BuildHarness.ps1 refuses
        # any other host by name. The floor is the oldest host the scripts must run on, so a
        # 7-only form a newer host added stays visible here instead of in a colleague's run.
        PSUseCompatibleSyntax      = @{
            Enable         = $true
            TargetVersions = @('7.4')
        }

        PSUseCompatibleCommands    = @{
            Enable = $false
        }

        PSUseCompatibleTypes       = @{
            Enable = $false
        }
    }
}
