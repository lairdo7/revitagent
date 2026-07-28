# Open Questions

## Revit-version / environment questions (answer when convenient — the build is configurable and currently defaults to Revit 2026, which is installed on this machine)

1. Which Revit version(s) must be supported company-wide? (2024 requires a .NET 4.8
   build variant; 2025/2026 share the .NET 8 build.)
2. Are models workshared on Revit Server, BIM 360/ACC (cloud worksharing), or file
   central? (Affects ownership checks and the detached-model detection tests.)
3. Which Fabrication configuration (database) version and profile do projects load?
   Is it network-hosted or local? Who owns write access to it?
4. Do users run Citrix/VDI or multiple simultaneous Revit sessions? (The pipe is
   per-user; multiple Revit *sessions* per user need a session-qualified pipe name —
   noted as a v0.2 item.)
5. Which Claude host will users run — Claude Desktop, Claude Code, or both? (Changes
   only the MCP registration snippet the installer prints.)
6. Any locale other than English installed? (Parameter resolution already prefers
   BuiltInParameter ids; testing on the second locale is still needed.)

## Company-standard information needed before the sheet-automation milestone

- Title block family/type per sheet size; company template (.rte) location.
- Sheet numbering rules (prefix by discipline/level? separator? zero padding).
- Sheet naming convention and browser organization scheme.
- View naming convention and the definitive list of view templates per view purpose.
- Standard scales per view type; viewport type names; title-off viewport type.
- Scope box / matchline standards; dependent-view policy for large floor plates.
- Schedule templates to place, and standard sheet locations/margins for them.
- Legend and key-plan standards; revision cloud/tag standards.
- Annotation standards: dimension types, tag families per category, text types.
- Fabrication: authoritative service list, pressure-class definitions (which spec/
  custom-data field the company treats as the pressure class), insulation specs.
- Permission roster: which users/groups get StandardEdit vs AdvancedFabricationEdit
  vs Administrator; where IT wants central config + audit logs collected.
