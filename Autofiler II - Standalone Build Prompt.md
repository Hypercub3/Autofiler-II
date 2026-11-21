# Build Autofiler II

Build a Windows desktop application called **Autofiler II** that helps people decide where their files belong. Its main screen is a filing queue. For each file, suggest plausible destination folders, rank them, and explain the evidence behind each suggestion. Let the user revise the plan and apply it to one file or a batch. Scanning, selecting a suggestion, and reprocessing a file are planning actions. Only an explicit filing action moves or renames a file.

Support two everyday uses. Someone can drop files into a folder they monitor and review the suggestions later, or open an existing folder tree for a one-time cleanup. Both use the same profiles, review queue, and filing history. Choose the language, framework, storage, and architecture that best deliver this behavior on Windows.

## Opening and monitoring folders

- **Open Folder** starts a one-time session. Let the user select a folder, load a saved profile, adjust the settings for this session, choose a scan depth, and click **Scan folder** when ready. Monitoring that folder requires an explicit choice.
- **Monitor folder** remembers the folder, its assigned profile, monitoring depth, and paused or running state across launches. During setup, offer a **Review existing files** toggle. Once the user clicks **Scan folder**, include existing eligible files at the chosen scan depth if the toggle is on. With it off, begin watching for future arrivals. Wait for a newly arrived file to finish copying before scanning it. Record an approved move within the tree as completed work so it does not come back as a new arrival.
- **Scan depth** determines which existing files to review on demand. **Monitoring depth** determines where to watch for new arrivals. Give each setting the choices **Root only**, **Up to X levels deep**, and **Entire folder tree**. The selected folder is level 0. Depth 1 includes the root and its immediate subfolders. Running a deeper manual scan leaves the monitoring depth as configured.
- Discover eligible destination folders under the selected root according to the profile. Searching for files and searching for places to put them have independent scopes. For example, a PDF dropped in the root can have `House\Repairs\Roof` as its best destination even when monitoring is root-only. A whole-tree cleanup can review files already in destination folders, suggest moves across branches, or mark a file reviewed in its current location.
- Run quietly in the Windows system tray. Closing the main window keeps monitoring active. From the tray, let the user reopen the queue and pause or resume individual folders. Keep pending work across pauses and restarts. Provide a File Explorer right-click command to organize one or more selected files on demand. That explicit command opens the selected files for review even if their monitored folder is paused. Other work in that folder stays paused.

## Building and reviewing a filing plan

Show the current folder path, original filename, planned filename, and planned destination for each queued file. Make it easy to see which rows are ready and which need a decision.

1. **Explain the destination ranking.** For each candidate, show its full path, a fit score, and a specific reason grounded in the evidence used. To understand a destination, use its path and the names of files already stored there. Limit inspection of those stored files to their names. To understand the file being organized, use its name, metadata, or contents as enabled in the profile. For example, if an invoice mentions Acme Roofing and a folder contains `Acme Roofing estimate.pdf`, show that connection. A user should be able to tell why this folder ranked above a different folder also named `Repairs`.
2. **Let the user settle the destination.** Preselect the best existing folder when there is a clear match. Leave an uncertain row pending and show the plausible alternatives. Let the user choose a lower-ranked candidate, browse to another folder, enter a new folder path, or keep the file in place. When the profile allows new-folder suggestions, label a proposed folder clearly. It becomes a ready destination only when accepted and is created when filing takes place.
3. **Treat the filename as a separate choice.** When filename suggestions are enabled, show a ranked list and preselect the highest-ranked name. Keep the original name visible. Let the user choose another candidate, edit a name, or keep the original without losing their destination choice. Preserve the file extension. When suggestions are disabled, use the original name.
4. **Apply only the ready work the user approves.** Allow filing one item, applying the batch of ready items, or deferring an item even when it has a good match. Show the number of files the action will affect, for example **File 9 files**. Leave deferred and unresolved rows in the queue. If analysis fails or a file cannot be read, explain what evidence was available and let the user choose a destination manually or retry.

## Profiles, rules, and the prompt library

Let the user save, load, edit, and delete named profiles. Reuse a profile for a monitored folder or a one-time session. Different monitored folders can use different profiles. Show the active profile and AI configuration beside the settings that affect a scan.

Give the user visible controls with plain-language labels for the following choices.

- Eligible file types and whether to analyze incoming file contents. Use a general file-type filter, including for users who want to process only documents.
- Whether filenames and metadata contribute to destination ranking.
- Whether deeper subfolders are eligible destinations and whether the app can suggest creating a folder.
- Whether to suggest filenames. Omit automatic audio/video metadata suffixes in filenames and automatic document creation dates in folder names.
- AI provider and model. Support **OpenAI**,**Google**,**Anthropic** and **OpenRouter** and let the user configure credentials and select the model for a profile.

Alongside those controls, accept plain-language instructions such as “Prefer the project folder when a document fits both a project and a general topic.” Provide separate, editable prompts for **Understand the incoming file**, **Rank destination folders**, and **Suggest filenames**. Give each its own **Restore default** button. Include a reusable prompt library where users can name and save custom prompts and select one for the corresponding task in a profile. Restoring a default in a profile preserves the saved library entry.

## History, corrections, and undo

For each completed filing, show the original name and location, current name and location, and the alternative destinations considered. Let the user act directly on a history entry.

- **Move to another destination** lets the user choose a saved alternative or browse for a folder and explicitly move the file there. Record the correction so the sequence of moves remains visible.
- **Reprocess selected** works from both history and the queue. Refresh the ranked destinations for one or more files with the active settings and show the results together in the queue. Preserve each manually selected destination even if its rank changes. Users can revise individual choices and click **File** once for the ready items. Reprocessing leaves the files where they are until that approval.
- **Undo** previews the name and location to be restored. Undoing the most recent move returns the file to its location immediately before that move, including its earlier filename if the move renamed it. Verify the file before moving or restoring it. Preserve existing files if a destination name is occupied, and explain anything that could not be moved or restored. If a batch partly succeeds, identify the outcome for each file.

## Acceptance walkthrough

Deliver a working Windows application and verify these workflows end to end.

1. Open a folder with ten eligible files in its root, enable **Review existing files** during monitoring setup, and click **Scan folder**. Ten files appear in the queue with their original names and locations intact.
2. Eight files have clear existing destinations, one has an uncertain match, and one proposes a new folder. The action reads **File 8 files**. Select a destination and the second-ranked filename for the uncertain file. The action now reads **File 9 files**. Apply it. Those nine files go to the displayed paths with the displayed names. The tenth stays queued and the proposed folder has yet to be created. Accept or replace that suggestion later and file the tenth individually.
3. From history, move one of the nine files directly to its runner-up folder. Inspect the correction, then undo it. The file returns to the folder it occupied immediately before the correction, and the history explains both actions.
4. Change the ranking instructions, select three history entries, and click **Reprocess selected**. In the queue, choose destinations manually for two files and reprocess all three together again. Fresh rankings appear for all three, the two manual choices survive, and all three files are still in place. Leave the third pending and click **File 2 files** to apply the two ready moves.
5. Pause one monitored folder and close the main window. Another monitored folder continues queuing arrivals under its own profile. Use the Explorer command on a file in the paused folder, review and file it, and verify that the folder is still paused.
6. Use **Open Folder** on an unmonitored tree containing files at levels 0, 1, and 2. A one-time scan at depth 1 queues eligible files at levels 0 and 1. A folder at level 2 can still be a destination. File one item, find its move in history, and confirm the folder is still absent from the monitored list.
7. With monitoring set to **Root only**, run an **Entire folder tree** scan. Move a previously filed document from one branch to another and keep a correctly filed document in place. Monitoring continues at the root. Change monitoring to depth 1 and verify that a new file at level 1 enters the queue while a new file at level 2 stays out. Switch monitoring to **Entire folder tree** and verify that a subsequent arrival at level 2 enters the queue.
