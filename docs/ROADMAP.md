# ITACHI roadmap by feature

Status key: **Є** — works today. **Частково** — a primitive exists, the named feature does not. **Ядро** — data/domain layer added, UI and tools are a later phase. **План** — not started.

## 1. Intelligence and memory

| Feature | Status | Where / what is missing |
|---|---|---|
| Digital Twin | Частково | `Memory` stores owner facts and settings; no single preferences/habits/goals model |
| Context Awareness | Частково | Recent turns, just-done actions, current window via `screen_look`; no unified context profile |
| Predictive AI | Є | `Predictor.Look` (deadlines, payments) plus `Watchtower` trend forecasts |
| Knowledge Graph | Частково | Entities, facts and links in the store, `Memory.Around`; no graph view |
| Self-Reflection | Частково | Research verifier and ledger check; no analysis of ITACHI's own mistakes |

## 2. Autonomy

| Feature | Status | Where / what is missing |
|---|---|---|
| Mission Control | Частково | `Work` tasks/projects and the video pipeline exist; big goals now have `Missions`, decomposition UI is later |
| Overnight Mode | План | Needs permission levels first (see Adaptive Autonomy); never for irreversible actions without approval |
| Background Intelligence | Частково | Reminders, routines and timers run in the background; no overnight work queue |
| Auto Recovery | Частково | Restart-safe database, interrupted turns are kept; no automatic retry of failed missions |
| Daily Intelligence Report | Частково | Morning `Briefer` exists; no report of work ITACHI itself completed overnight |

## 3. Computer control

| Feature | Status | Where / what is missing |
|---|---|---|
| Visual Computer Agent | Є | `screen_look`, press, scroll, type in `Hands` + tools |
| App Intelligence | Частково | Known sites and open-app detection; no catalogue of installed apps and their purposes |
| Smart File Manager | Частково | `file_find`/`file_open`; sorting and organizing files are not built |
| Workflow Automation | Частково | Workflows and the video pipeline; no user workflow builder |
| PC Health Monitor | Є | CPU/GPU/RAM/heat instrument in the cockpit |

## 4. Unusual abilities

| Feature | Status | Where / what is missing |
|---|---|---|
| AI Command Center | Частково | Cockpit panels and MCP for other assistants; no single agent control view |
| Multi-Agent Collaboration | Частково | Several minds with fallback; agents do not yet plan together |
| Reality Timeline | Частково | Turns and the append-only action ledger exist; no timeline view |
| Smart Notifications | Частково | Quiet/attention modes and reminders; no importance scoring |
| Personal Knowledge Vault | Є | Local memory store with natural-language `memory_search` |

## 5. Interface

| Feature | Status | Where / what is missing |
|---|---|---|
| 3D Holographic Avatar | Частково | The cockpit eye and panels animate; there is no 3D avatar with emotions |
| Adaptive HUD | Є | Scenes change the HUD per task (research, today, system, focus) |
| Live System Map | Частково | System instrument shows load; no map of ITACHI's own modules |
| Voice Personality | Частково | Voice choice exists; character/personality settings do not |
| Mobile Companion | Частково | The phone can send tasks and notes; full remote control is later (Section 9.4) |

## 6. Smart saving (PS5)

| Feature | Status | Notes |
|---|---|---|
| Smart Piggy Bank | Є | `Missions` + `piggy_entries`, cockpit panel, voice deposits |
| Auto Calculator | Є | `PiggyProgress` (saved, remaining, percent) on the panel |
| Saving Calendar | Частково | Last 14 days as bars on the panel; full calendar is later |
| Money Timeline | Частково | Recent entries on the panel; full timeline view is later |
| What If Calculator | Ядро | `PiggyMath.ProjectedDate` |
| Saving Streak | Ядро | `PiggyMath.StreakDays`, `Missions.Streak` |
| Bonus Money | Ядро | Entry kind `bonus`, separate from `deposit` |
| No-Spend Challenge | Є | Start by voice, “spent” entries break it, clean days on the panel |

## 7. AI finance

| Feature | Status | Notes |
|---|---|---|
| ITACHI Financial Brain | Ядро | Recent-saving average in `Missions.Predict` |
| AI Saving Coach | Ядро | `PiggyMath.WeeklyNeeded`, `Missions.CoachWeekly` |
| Purchase Date Predictor | Ядро | `Missions.Predict` — null, not a guess, when nothing was saved recently |
| Price Intelligence | Є | Dated price observations with history and stats in `Shops` |
| Deal Scanner | Є | Drops of 5%+ below a shop's earlier minimum, over stored observations |
| AI Purchase Advisor | Частково | Bundle comparison plus purchase-moment verdict inform the choice; no single recommendation engine |
| Voice Commands (piggy) | Є | «поклав 500 на PS5», «витратив …», «бонус …», «стан скарбнички» |
| Daily AI Briefing | Є | Morning briefing includes the piggy line when a goal mission exists |

## 8. Gamification and buying a PS5

| Feature | Status | Notes |
|---|---|---|
| Mission System | Ядро | `Missions` goals; suggested deposit tasks are Phase 2 |
| Achievement Collection | Ядро | `Missions.Achievements` milestone keys |
| XP System | Ядро | 1 XP per whole unit saved (`PiggyProgress.Xp`) |
| Level Progression | Ядро | `PiggyMath.Level`, ten levels across the goal |
| Unlockable Rewards | План | Cosmetics hook after the piggy panel exists |
| PS5 Countdown | Ядро | Target date + projected date; countdown view is Phase 2 |
| PS5 Store Radar (Sumy) | Є | Source list of UA shops, `shop_radar`/`shop_observe` tools, voice radar command; live prices are recorded from pages actually opened |
| Offline Stock Checker | Частково | City-tagged observations (incl. Sumy); no scheduled automatic re-check, so "no recent observation" means not confirmed |
| Price History | Є | Daily closing prices and stats from dated observations |
| Bundle Comparator | Є | Bundles per mission with extras-vs-cheapest and best-for-budget |
| Warranty Checker | Частково | Research can read warranty terms; no structured checker |
| TV Compatibility | Частково | Research can answer; no saved TV profile to check against |
| Purchase Checklist | Є | Stored per mission, shown on the panel, ticked via assistant tool |
| Best Purchase Moment | Є | `BestMoment` verdict from observed history (good_time / wait_for_a_drop / neutral, honest about little data) |

## 9. Next-level intelligence

| # | Feature | Status | Notes |
|---|---|---|---|
| 1 | Intent Memory | Частково | `intents` table + `AddIntent`/`OpenIntents`, exposed via `intent_list`/`piggy_status` tools; automatic surfacing in conversation is later |
| 2 | Parallel Future Simulator | Є | `FutureSimulator`: buy now / wait 30 days / skip, ranked by the same engine, assumptions in the labels |
| 3 | Personal Decision Engine | Є | `DecisionEngine` weighs budget, goal fit, risk, reversibility, timeliness and past similar decisions; every verdict is logged |
| 4 | Contradiction Detector | Частково | Memory already detects conflicting facts and keeps the owner's |
| 5 | Mission Continuity | Ядро | `Checkpoint` stores next step and last error; resume-after-restart flow is Phase 2 |
| 6 | Self-Audit Intelligence | Частково | Research verifier + ledger verification exist |
| 7 | Autonomous Research Lab | Частково | `Research.Topic` gathers, writes, verifies and saves a report; UK/UA news locale added |
| 8 | Predictive Problem Detection | Є | `Watchtower`: disk-fill trend forecast from hourly samples, repeated ledger failures per capability |
| 9 | Action Preview | Є | Multi-command and workflow runs show the whole plan before the first step; Guardian approvals still gate single actions |
| 10 | Time Machine for Actions | Частково | Ledger + undo for some actions; restore points and history view are later |
| 11 | Digital Environment Map | Частково | Apps, files, tasks, connectors exist separately; one map is later |
| 12 | Adaptive Autonomy | Є | Guardian categories (search/organize/control/message/delete/spend) with auto/ask/never levels, settable by voice; irreversible actions still always ask |
| 13 | ITACHI Anywhere | Частково | Phone sends tasks/notes today; remote PC status/approval is later |
| 14 | Context Bridge | Частково | Shared store across phone tasks and PC turns; explicit handoff is later |
| 15 | Life Mission System | Ядро | `Missions.cs`; decomposition into tasks and the panel are Phase 2 |

## Implementation order

1. **Phase 1 (this change):** missions, piggy bank, intents/checkpoints domain and storage; Ukrainian research triggers; tests.
2. **Phase 2 (done):** piggy/mission panel and 14-day saving bars, voice deposit commands (“поклав 500 на PS5”), morning-briefing piggy line, No-Spend Challenge, purchase checklist, action-plan preview.
3. **Phase 3 (done):** shop radar for Sumy with dated price observations (Price History), Deal Scanner, Bundle Comparator, Best Purchase Moment.
4. **Phase 4 (done):** Decision Engine, Future Simulator, predictive problems, per-category autonomy levels.
5. **Phase 5:** Overnight Mode on top of Phase 4 permissions, multi-agent planning, full mobile control, 3D avatar, live system map.
