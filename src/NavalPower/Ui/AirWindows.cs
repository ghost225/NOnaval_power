using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using NOrders;

namespace NavalPower
{
    // Air operations: the whole air picture in one window, a window per flight
    // for giving it orders, and the flight deck for putting more up.
    internal sealed partial class CommandUi
    {
        private LoadoutPlan plan;
        private string suggestion;
        private readonly HashSet<string> collapsed = new HashSet<string>();

        // ---- the air picture -------------------------------------------------

        // Every flight we command, grouped by the deck it came off. A fixed
        // strip of six chips ran out of room at about four flights; a list
        // grows, and a group that is not wanted folds away to one line.
        private void AirPage(Surface s)
        {
            Airbase field = CommandState.Airfield;
            List<Flight> airborne = FlightOrders.All();
            bool deck = field != null;

            s.Title("AIR OPERATIONS  ·  " + airborne.Count + " airborne");

            if (deck)
            {
                Airfields.Hangars(field, out int ready, out int busy);
                s.Row("LAUNCH AN AIRCRAFT…   ·   " + ready + " free" +
                    (busy > 0 ? ", " + busy + " working" : "") + "   ·   " + Airfields.Inventory(field),
                    () => s.Show(DeckPage));
            }

            if (airborne.Count == 0) s.Info("Nothing airborne.", Theme.TextMuted);

            // Groups in a stable order, so rows do not jump about between
            // refreshes when nothing has actually changed.
            var groups = new SortedDictionary<string, List<Flight>>();
            foreach (Flight flight in airborne)
            {
                string home = flight.HomeName;
                if (!groups.TryGetValue(home, out List<Flight> members)) groups[home] = members = new List<Flight>();
                members.Add(flight);
            }

            foreach (KeyValuePair<string, List<Flight>> group in groups)
            {
                string home = group.Key;
                bool folded = collapsed.Contains(home);
                int trouble = 0;
                foreach (Flight flight in group.Value) if (NeedsYou(flight)) trouble++;

                Button header = s.Row((folded ? "▸  " : "▾  ") + home.ToUpperInvariant() + "   ·   " +
                    group.Value.Count + " aircraft" +
                    (trouble > 0 ? "   ·   " + UiKit.Tint(trouble + " need attention", FlightIcons.Attention) : ""), () =>
                {
                    if (!collapsed.Remove(home)) collapsed.Add(home);
                });
                header.image.color = Theme.SurfaceRaised;
                Surface.Edge(header, trouble > 0 ? FlightIcons.Attention : FlightIcons.Own);
                if (folded) continue;

                // Wings first, each folding to one line, then single aircraft:
                // home, then wing, then each aircraft in it.
                var wings = new SortedDictionary<string, List<Flight>>();
                var singles = new List<Flight>();
                foreach (Flight flight in group.Value)
                {
                    if (flight.Wing == null) { singles.Add(flight); continue; }
                    if (!wings.TryGetValue(flight.Wing, out List<Flight> members)) wings[flight.Wing] = members = new List<Flight>();
                    members.Add(flight);
                }
                foreach (KeyValuePair<string, List<Flight>> wing in wings)
                {
                    wing.Value.Sort((a, b) => string.CompareOrdinal(a.Label ?? "", b.Label ?? ""));
                    WingHeader(s, wing.Key, wing.Value);
                    if (collapsed.Contains("wing:" + wing.Key)) continue;
                    foreach (Flight member in wing.Value) FlightRow(s, member, true);
                }
                foreach (Flight flight in singles) FlightRow(s, flight, false);
            }

            if (airborne.Count > 0)
                s.Row("All flights recover", () =>
                {
                    foreach (Flight flight in FlightOrders.All()) WingOrders.ReturnToBase(flight);
                    CommandState.Say(airborne.Count + " flight(s) recovering");
                });

            if (deck)
            {
                List<DeckMovement> traffic = DeckTraffic.Movements(field);
                if (traffic.Count > 0)
                {
                    s.Info((CommandState.Base != null ? "FIELD TRAFFIC  ·  " : "DECK TRAFFIC  ·  ") +
                        Airfields.NameOf(field));
                    foreach (DeckMovement movement in traffic)
                    {
                        Button entry = s.Row((movement.Ours ? "▸ " : "") + movement.Name + "  ·  " +
                            Phase(movement.Phase) + "  ·  " + movement.Detail, () => { });
                        entry.GetComponentInChildren<Text>().color =
                            movement.Phase == TrafficPhase.Queued ? Theme.TextMuted : Theme.Text;
                        Surface.Edge(entry,
                            movement.Phase == TrafficPhase.Recovering ? FlightIcons.Attention
                            : movement.Phase == TrafficPhase.Queued ? Theme.TextFaint
                            : movement.Ours ? Theme.Accent : Theme.TextMuted);
                    }
                }
            }

            s.Row("Command an airfield…", () => s.Show(AirfieldsPage));
        }

        // Land bases the faction holds, nearest first. Taking command of one
        // moves the view over it; its hangars, and the runway-only airframes
        // a deck cannot host, are then what the launch page offers.
        private void AirfieldsPage(Surface s)
        {
            List<Airbase> fields = Airfields.Friendly();
            s.Title("AIRFIELDS  ·  " + fields.Count + " held");
            if (fields.Count == 0) s.Info("Your faction holds no land airfields.", Theme.TextMuted);
            foreach (Airbase field in fields)
            {
                Airbase chosen = field;
                Airfields.Hangars(field, out int ready, out int busy);
                bool here = CommandState.Base == field;
                bool usable = Airfields.CanCommand(field, out string why);
                Button row = s.Row(Airfields.NameOf(field) + "   ·   " +
                    (ready + busy == 0 ? "no hangars" : Airfields.Inventory(field) + "  ·  " + ready + " free") +
                    (here ? "   ·   commanding" : usable ? "" : "   ·   " + why), () =>
                    {
                        if (here) return;
                        MapCommand.Instance?.EnterAirfield(chosen);
                    });
                if (here) row.image.color = Theme.AccentFill;
                else if (!usable) row.GetComponentInChildren<Text>().color = Theme.TextMuted;
            }
            s.Info("Shift-click an airbase on the map to take command of it directly.", Theme.TextMuted);
            s.Row("Back to air operations", () => s.Show(AirPage));
        }

        // A wing on one line: its size and type, what its lead is doing, the
        // lowest fuel in it, and whether any of it needs you. Folds away.
        private void WingHeader(Surface s, string wing, List<Flight> members)
        {
            string key = "wing:" + wing;
            bool folded = collapsed.Contains(key);
            Flight lead = Wings.LeadOf(members[0]);
            float fuel = float.MaxValue;
            int trouble = 0;
            foreach (Flight member in members)
            {
                fuel = Mathf.Min(fuel, member.FuelPercent);
                if (NeedsYou(member)) trouble++;
            }
            int waiting = LaunchQueue.QueuedInWing(wing) + FlightOrders.PendingInWing(wing);
            Button header = s.Row(" " + (folded ? "▸ " : "▾ ") + wing + " · " + members.Count + "× " + lead.TypeName +
                " · " + (lead.Status ?? ShortTask(lead)) + " · " + fuel.ToString("0") + "% fuel" +
                (waiting > 0 ? " · " + waiting + " to launch" : "") +
                (trouble > 0 ? "  ·  " + UiKit.Tint(trouble + " need attention · " + FirstAttention(members), FlightIcons.Attention) : ""), () =>
                {
                    if (!collapsed.Remove(key)) collapsed.Add(key);
                });
            // Neutral, with the lead's state as an edge.
            header.image.color = Wings.Members(wing).Contains(CommandState.SelectedFlight)
                ? Theme.Dim(Theme.Accent, 0.3f) : Theme.Control;
            Surface.Edge(header, FlightIcons.For(lead));
        }

        private static string FirstAttention(List<Flight> members)
        {
            foreach (Flight member in members) if (member.Attention != null) return member.Attention;
            return "";
        }

        private void FlightRow(Surface s, Flight flight, bool underWing)
        {
            Flight shown = flight;
            bool selected = CommandState.SelectedFlight == flight;
            string role = flight.Wing != null && Wings.IsLead(flight) ? "lead · " : "";
            string attention = flight.Attention;
            // Tight: every character counts beside the joystick and camera.
            // Under its wing's header, "Raven 1-2" is just "1-2".
            Button row = FlightControlsRow(s, ShortCallsign(flight) + " · " + role + (flight.Status ?? ShortTask(flight)) +
                " · " + flight.FuelPercent.ToString("0") + "% · " + flight.StoresSummary + FlareTag(flight, true) +
                (attention != null ? " · " + UiKit.Tint(attention.ToUpperInvariant(), FlightIcons.Attention) : ""),
                () => OpenFlight(shown), flight);
            // Readable first: white text on a neutral row, the flight's state as
            // an edge in its map colour.
            row.GetComponentInChildren<Text>().color =
                flight.Mode == FlightMode.ReturnToBase && !NeedsYou(flight) ? Theme.TextMuted : Theme.Text;
            row.image.color = selected ? Theme.AccentFill : Theme.RowFill;
            Surface.Edge(row, FlightIcons.For(flight), inset: underWing ? 14f : 0f);
        }

        // Flares left, coloured when they are running out.
        private static string ShortCallsign(Flight flight)
        {
            string label = flight.Label, wing = flight.Wing;
            if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(wing) || !label.StartsWith(wing) || label.Length == wing.Length) return flight.Name;
            int space = wing.LastIndexOf(' ');
            return wing.Substring(space + 1) + label.Substring(wing.Length);
        }

        private static string FlareTag(Flight flight, bool compact = false)
        {
            if (flight.Aircraft?.countermeasureManager == null) return "";
            float left = IrDefence.FlareFraction(flight.Aircraft);
            string tag = (compact ? " · FL " : "  ·  flares ") + (left * 100f).ToString("0") + "%";
            return left <= 0f ? UiKit.Tint(tag, Theme.Bad) : left <= Settings.FlareReserve.Value ? UiKit.Tint(tag, Theme.Warn) : tag;
        }

        // Low on fuel, under fire, or out of what it was sent to use: a strike
        // flight with no bombs left needs bringing home even with a full load
        // of air-to-air.
        private static bool NeedsYou(Flight flight) => flight.Attention != null;

        private static string ShortTask(Flight flight)
        {
            switch (flight.Mode)
            {
                case FlightMode.Route: return "route · " + flight.Route.Count + " leg(s)";
                case FlightMode.Orbit: return "on station";
                case FlightMode.Station: return "escort";
                case FlightMode.Strike: return "strike";
                case FlightMode.Jam: return "jamming";
                case FlightMode.Cargo: return "cargo";
                case FlightMode.Egress: return flight.Cranking ? "crank" : "egress";
                case FlightMode.Engage: return "weapons free";
                case FlightMode.Formation: return flight.Escorting != null && Wings.LeadOf(flight) == flight ? "escorting" : "formation";
                default: return "recovering";
            }
        }

        private static string Phase(TrafficPhase phase) =>
            phase == TrafficPhase.Queued ? "queued"
            : phase == TrafficPhase.Launching ? "launching" : "recovering";

        // ---- one flight ------------------------------------------------------

        // Beside the list it was picked from, rather than wherever it was last
        // dragged or on the far side of the screen: the two are used together.
        // Where it was last left, like every other window; the first time,
        // beside the air operations window if that is open.
        internal void OpenFlight(Flight flight)
        {
            Ensure();
            // Tasking a flight: a weapon left armed in the weapons window would
            // otherwise take every right-click -- a bearing shot for a click on
            // the map, a ship's attack for a click on a contact -- and the
            // flight never got its orders.
            if (CommandState.SelectedKey != null)
            {
                CommandState.SelectedKey = null;
                CommandState.Say("Weapon released · tasking " + flight.Name);
            }
            // The planner open: the flight chosen now gets a tab and the map's
            // clicks, the plans already made stay as tabs of their own.
            if (CommandState.StrikePlanning != null && windows.TryGetValue("strike", out Surface planner) && planner.IsOpen)
            {
                Flight lead = Wings.LeadOf(flight) ?? flight;
                if (lead != CommandState.StrikePlanning)
                {
                    CommandState.StrikePlanning = lead;
                    planner.Show(x => StrikePlannerPage(x, lead));
                    CommandState.Say("Strike planner · now planning " + (lead.Wing ?? lead.Name));
                }
            }
            Surface window = Window("flight");
            bool wasOpen = window.IsOpen;
            window.Show(s => FlightPage(s, flight));
            if (wasOpen) return;
            Vector2 fallback = DropUp(window, ToolFor("air"));
            if (windows.TryGetValue("air", out Surface air) && air.IsOpen)
            {
                Vector2 at = air.Panel.anchoredPosition;
                float x = at.x - window.Width - 8f;
                if (x < 8f) x = at.x + air.Width + 8f;       // no room to its left
                fallback = new Vector2(x, at.y);
            }
            window.Place(fallback);
        }

        // While this window is open the map tasks this flight, including from
        // its sub-pages: an altitude change on the way to laying down a route
        // does not hand the map back to the ship.
        private void FlightPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            string attention = flight.Attention;       // read before acknowledging, so it shows once here
            flight.Acknowledge();

            // Status: what it is doing, what it has, and anything wrong.
            s.Title(flight.Name.ToUpperInvariant() + "  ·  " + flight.TypeName + "  ·  " + flight.Describe());
            s.Info(flight.FuelPercent.ToString("0") + "% fuel  ·  " + flight.StoresSummary + FlareTag(flight) +
                "  ·  from " + flight.HomeName + (flight.Wing != null
                    ? "  ·  " + (Wings.IsLead(flight) ? "lead of " + flight.Wing : "formation on " + Wings.LeadOf(flight).Name) : ""),
                flight.FuelPercent < Settings.LowFuelAlert.Value ? Theme.Bad : Theme.Text);
            if (attention != null) s.Info(UiKit.Tint(attention.ToUpperInvariant(), Theme.Bad));
            s.Info(CommandState.AwaitingCargoZone == flight
                    ? UiKit.Tint("WAITING FOR A " + (CommandState.AwaitingAirdrop ? "DROP" : "LANDING") +
                                 " ZONE  ·  right-click the map", Theme.Accent)
                : flight.Mode == FlightMode.Cargo
                    ? UiKit.Tint((flight.Airdrop ? "AIRDROP" : "DELIVERY") + " UNDER WAY", Theme.Accent) + "  ·  right-click the map to move the zone"
                : flight.Route.Count > 0
                    ? "Right-click map: task area · shift: route  ·  " + flight.Route.Count + " leg(s) queued"
                    : "Right-click map: task area · shift: route · right-click a contact: attack · shift: add to strike plan", Theme.TextMuted);

            StrikePlanSection(s, flight);

            // The orders given most, one click each.
            Button[] quick = s.Group(new[] { "Hold here", "Return to base", "Weapons free" }, i =>
            {
                switch (i)
                {
                    case 0:
                        WingOrders.SetArea(flight, flight.Aircraft.GlobalPosition(), flight.OrbitRadius);
                        CommandState.Say(flight.Name + " · holding overhead");
                        break;
                    case 1:
                        WingOrders.ReturnToBase(flight);
                        CommandState.Say(flight.Name + (flight.RearmAtHome ? " · home to rearm, then back out" : " · recovering"));
                        break;
                    default:
                        WingOrders.Engage(flight);
                        CommandState.Say(flight.Name + " · weapons free · it will hunt on its own");
                        break;
                }
            });
            if (flight.Mode == FlightMode.ReturnToBase) quick[1].image.color = Theme.AccentFill;
            if (flight.Mode == FlightMode.Engage) quick[2].image.color = Theme.AccentFill;
            // What coming home means: park and stand down, or -- at a land
            // airfield -- rearm, refuel and go back out to the task. A deck
            // always parks.
            Button[] home = s.Group(new[] { "Home: park", "Home: rearm & go back" }, i =>
            {
                WingOrders.SetRearmAtHome(flight, i == 1);
                CommandState.Say(flight.Name + (i == 1
                    ? " · at an airfield it will rearm, refuel and go back out · a ship's deck still parks it"
                    : " · will park and stand down when home"));
            });
            home[flight.RearmAtHome ? 1 : 0].image.color = Theme.AccentFill;

            // Everything else, a page each, each row showing where it stands.
            s.Row("Tasking  ▸   " + ShortTask(flight) + (flight.Mode == FlightMode.Orbit
                ? "  ·  " + UnitConverter.DistanceReading(flight.OrbitRadius) : ""), () => s.Show(x => TaskingPage(x, flight)));
            // A wingman's own height follows its slot moment to moment; the
            // wing's ordered height is the lead's.
            Flight heightOf = flight.Mode == FlightMode.Formation ? Wings.LeadOf(flight) : flight;
            s.Row("Height  ▸   " + UnitConverter.AltitudeReading(heightOf.Altitude) + (heightOf != flight ? "  ·  the wing's" : ""),
                () => s.Show(x => AltitudePage(x, flight)));
            s.Row("Rules & weapons  ▸   " + FlightOrders.Describe(flight.Roe) + "  ·  " +
                (flight.ConfineToArea ? "inside task area" : "anywhere in reach"), () => s.Show(x => RulesPage(x, flight)));
            if (flight.Wing != null || JoinableWings(flight).Count > 0)
                s.Row("Wing  ▸   " + (flight.Wing != null
                    ? flight.Wing + "  ·  " + Wings.Members(flight.Wing).Count + " aircraft" + (Wings.IsLead(flight) ? "  ·  lead" : "")
                    : "not in a wing"), () => s.Show(x => WingPage(x, flight)));
            s.Row("Aircraft  ▸   camera · " + (flight.Wing != null ? "stores" : "callsign · stores"), () => s.Show(x => AircraftPage(x, flight)));

            Button seat = s.Row("TAKE THE CONTROLS  ·  fly it yourself", () =>
            {
                if (!PilotSeat.Take(flight, out string why)) CommandState.Say(flight.Name + " · " + why);
            });
            seat.image.color = Theme.Dim(Theme.Accent, 0.3f);
        }

        // Where it goes and what it does there.
        private void TaskingPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  tasking  ·  " + ShortTask(flight));
            Back(s, flight);

            // Jamming: offer the ideal area -- as far back as keeps every
            // target in reach -- where the current one is not it. It shows on
            // the map as the dimmer ring.
            if (flight.Mode == FlightMode.Jam && JamPlanner.Ideal(flight, out Vector3 ideal, out _) is int covered && covered > 0 &&
                FastMath.Distance(ideal.ToGlobalPosition(), flight.OrbitCentre) > 500f)
            {
                int all = JamPlanner.Targets(flight).Count;
                Row(s, flight, "Move to ideal jamming range  ·  " + UnitConverter.DistanceReading(FastMath.Distance(ideal.ToGlobalPosition(), flight.OrbitCentre)) +
                    " from its area" + (covered < all ? "  ·  covers " + covered + " of " + all : ""), () =>
                    {
                        JamPlanner.MoveToIdeal(flight);
                        CommandState.Say(flight.Name + " · jamming from the ideal range");
                    });
            }
            if (flight.JamTargets.Count > 0 && flight.Mode != FlightMode.Jam && FlightOrders.KeepsJamming(flight.Mode))
                Row(s, flight, "Stop jamming  ·  " + flight.JamTargets.Count + " target(s)", () =>
                {
                    FlightOrders.StopJamming(flight);
                    CommandState.Say(flight.Name + " · jamming stopped");
                });
            Row(s, flight, "Hold here  ·  task area on the aircraft", () =>
            {
                WingOrders.SetArea(flight, flight.Aircraft.GlobalPosition(), flight.OrbitRadius);
                CommandState.Say(flight.Name + " · holding overhead");
            });
            Button station = Row(s, flight, "Station on " + flight.HomeName + "  ·  offboard sensor", () =>
            {
                WingOrders.Station(flight);
                CommandState.Say(flight.Name + " · keeping company");
            });
            if (flight.Mode == FlightMode.Station && flight.StationShip == null) station.image.color = Theme.AccentFill;
            if (TaskForces.All.Count > 0)
                s.Row("Cover a task force…", () => s.Show(x => CoverForcePage(x, flight)));
            Flight escortLead = Wings.LeadOf(flight);
            if (escortLead?.Escorting != null)
            {
                Button stop = Row(s, flight, "Stop escorting " + (Wings.EscortedLead(flight)?.Wing ?? escortLead.Escorting.Name), () =>
                {
                    Wings.StopEscort(flight);
                    CommandState.Say((escortLead.Wing ?? escortLead.Name) + " · escort released");
                });
                stop.image.color = Theme.AccentFill;
            }
            else s.Row("Escort a flight or wing…", () => s.Show(x => EscortPage(x, flight)));
            if (CargoMissions.CanCarry(flight.Aircraft))
            {
                Button cargo = s.Row(
                    CommandState.AwaitingCargoZone == flight
                        ? "Cargo  ·  " + (CommandState.AwaitingAirdrop ? "airdrop" : "landing") + "  ·  waiting for a zone"
                    : flight.Mode == FlightMode.Cargo
                        ? "Cargo  ·  " + (flight.Airdrop ? "airdrop" : "landing") + "  ·  change the zone"
                        : "Cargo  ·  land or airdrop at a point…",
                    () => s.Show(x => CargoPage(x, flight)));
                if (flight.Mode == FlightMode.Cargo || CommandState.AwaitingCargoZone == flight)
                    cargo.image.color = Theme.AccentFill;
            }
            s.Row("Task area radius  ·  " + UnitConverter.DistanceReading(flight.OrbitRadius), () => s.Show(x => RadiusPage(x, flight)));
            if (flight.Route.Count > 0)
                Row(s, flight, "Clear the route  ·  " + flight.Route.Count + " leg(s)", () =>
                {
                    WingOrders.SetArea(flight, flight.Aircraft.GlobalPosition(), flight.OrbitRadius);
                    CommandState.Say(flight.Name + " · route cleared");
                });
        }

        // How freely it fights, and with what.
        private void RulesPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  rules & weapons");
            Back(s, flight);
            s.Row("Rules of engagement  ·  " + FlightOrders.Describe(flight.Roe), () => s.Show(x => FlightRoePage(x, flight)));
            // Missiles at one target at a time, the whole wing's: Auto is the
            // defaults in the settings.
            s.Info("Guided rounds per target (missiles, glide bombs)  ·  " + (flight.MissilesPerTarget > 0 ? flight.MissilesPerTarget.ToString()
                : "auto (air " + Settings.MissilesPerAirTarget.Value + ", surface " +
                  (Settings.MissilesPerSurfaceTarget.Value > 0 ? Settings.MissilesPerSurfaceTarget.Value.ToString() : "as needed") + ")"), Theme.TextMuted);
            PerTargetStepper(s, flight, () => s.Show(x => RulesPage(x, flight)));
            // A toggle stays on its page, so the change can be seen.
            Button confine = s.Row(flight.ConfineToArea ? "Fights only inside its task area" : "Fights anywhere in reach", () =>
            {
                WingOrders.SetConfined(flight, !flight.ConfineToArea);
                CommandState.Say(flight.Name + (flight.ConfineToArea
                    ? " · will fight only inside its task area"
                    : " · released to engage anywhere in reach"));
            });
            if (flight.ConfineToArea) confine.image.color = Theme.AccentFill;
            Button free = Row(s, flight, "WEAPONS FREE  ·  hand to the AI", () =>
            {
                WingOrders.Engage(flight);
                CommandState.Say(flight.Name + " · weapons free · it will hunt on its own");
            });
            if (flight.Mode == FlightMode.Engage) free.image.color = Theme.AccentFill;
            TurretSection(s, flight);
            s.Info("Stores  ·  " + flight.Stores, Theme.TextMuted);
            float flares = IrDefence.FlareFraction(flight.Aircraft);
            s.Info("Countermeasures  ·  " + IrDefence.Readout(flight.Aircraft),
                flares <= 0f ? Theme.Bad : flares <= Settings.FlareReserve.Value ? Theme.Warn : Theme.TextMuted);
        }

        // Turret mounts (a chin gun, side guns, a ventral turret): their own
        // rules of engagement over the flight's, as a ship's weapons have, the
        // chip on the right cycling follows-the-flight, free, tight, hold.
        // Only for an aircraft that has turrets. A helicopter's turret is flown
        // a gunship pass when struck with; a fixed-wing's fires at what it can
        // reach and is no strike weapon.
        private void TurretSection(Surface s, Flight flight)
        {
            var names = new Dictionary<string, string>();
            var rounds = new Dictionary<string, int>();
            var opportunistic = new HashSet<string>();
            foreach (Flight member in Wings.Group(Wings.LeadOf(flight) ?? flight))
            {
                if (member.Aircraft == null || member.Aircraft.weaponStations == null) continue;
                foreach (WeaponStation station in member.Aircraft.weaponStations)
                {
                    if (station?.WeaponInfo == null || !station.HasTurret()) continue;
                    string key = FlightOrders.WeaponKey(station.WeaponInfo);
                    names[key] = station.WeaponInfo.weaponName ?? key;
                    rounds.TryGetValue(key, out int n);
                    rounds[key] = n + station.Ammo;
                    if (TurretRules.OpportunisticOnly(member.Aircraft, station)) opportunistic.Add(key);
                }
            }
            if (names.Count == 0) return;
            s.Info("TURRETS  ·  free fires at will  ·  tight: the ordered target and who fired on the flight  ·  hold: silent  ·  the whole wing's", Theme.TextFaint);
            foreach (KeyValuePair<string, string> entry in names)
            {
                string key = entry.Key;
                EngagementMode? own = TurretRules.OwnMode(flight, key);
                EngagementMode shown = TurretRules.ModeFor(flight, key);
                string chip = own == null ? "·" : own == EngagementMode.WeaponsFree ? "F" : own == EngagementMode.WeaponsTight ? "T" : "H";
                System.Action cycle = () =>
                {
                    EngagementMode? next = own == null ? EngagementMode.WeaponsFree
                        : own == EngagementMode.WeaponsFree ? EngagementMode.WeaponsTight
                        : own == EngagementMode.WeaponsTight ? EngagementMode.WeaponsHold
                        : (EngagementMode?)null;
                    WingOrders.SetTurretMode(flight, key, next);
                    CommandState.Say(entry.Value + " · " + (next.HasValue ? EngagementPolicy.Describe(next.Value) : "follows the flight's rules"));
                    s.Show(x => RulesPage(x, flight));
                };
                Button row = s.Row(entry.Value + " (turret)  ·  " + rounds[key] + " rds  ·  " +
                    (own == null ? "follows the flight, " + EngagementPolicy.Describe(shown).ToLowerInvariant() : EngagementPolicy.Describe(own.Value).ToLowerInvariant()) +
                    (opportunistic.Contains(key) ? "  ·  fires at what it can reach; not a strike weapon" : "  ·  gunship pass when struck with"),
                    cycle, chip, cycle, out Button chipButton);
                Text chipText = chipButton.GetComponentInChildren<Text>();
                chipText.color = own == null ? Theme.TextMuted : own == EngagementMode.WeaponsFree ? Theme.Good
                    : own == EngagementMode.WeaponsTight ? Theme.Warn : Theme.Bad;
            }
        }

        // Who it flies with.
        private void WingPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  wing");
            Back(s, flight);
            if (flight.Wing != null)
            {
                WingRows(s, flight);
                s.Row("Wing name  ·  " + flight.Wing + "  ·  rename, and every member with it",
                    () => s.Show(x => WingNamePage(x, flight)));
                Row(s, flight, "Detach " + flight.Name + " from " + flight.Wing, () =>
                {
                    Wings.Detach(flight);
                    CommandState.Say(flight.Name + " · detached · now its own flight");
                });
            }
            else if (JoinableWings(flight).Count > 0)
                s.Row("Join a wing…", () => s.Show(x => JoinWingPage(x, flight)));
        }

        // The airframe itself: its name, a camera on it, and what it carries.
        private void AircraftPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  aircraft");
            Back(s, flight);
            if (flight.Wing == null)
                s.Row("Callsign  ·  " + flight.Name + "  ·  rename", () => s.Show(x => RenamePage(x, flight)));
            else
                s.Info("Callsign " + flight.Name + " comes from the wing's name, set on the Wing page", Theme.TextMuted);
            if (feedView != null)
            {
                bool pinned = feedView.IsPinned(flight.Aircraft);
                Button feed = Row(s, flight, pinned ? "Close its camera feed" : "Pin a camera feed on it", () =>
                {
                    feedView.Pin(flight.Aircraft, out string reason);
                    CommandState.Say(flight.Name + " · " + reason);
                });
                if (pinned) feed.image.color = Theme.AccentFill;
            }
            s.Info(flight.TypeName + "  ·  from " + flight.HomeName, Theme.TextMuted);
            s.Info("Stores  ·  " + flight.Stores, Theme.TextMuted);
        }

        // A row that gives an order and returns to the flight's main page.
        private Button Row(Surface s, Flight flight, string label, System.Action order) =>
            s.Row(label, () => { order(); s.Show(x => FlightPage(x, flight)); });

        private void Back(Surface s, Flight flight) => s.Row("◀  Back", () => s.Show(x => FlightPage(x, flight)));

        // The wing it flies with: every member, who leads, and who is still to
        // come off the deck. Orders given here go to the whole wing.
        private void WingRows(Surface s, Flight flight)
        {
            List<Flight> members = Wings.Members(flight.Wing);
            int waiting = LaunchQueue.QueuedInWing(flight.Wing) + FlightOrders.PendingInWing(flight.Wing);
            s.Info(UiKit.Tint("WING " + flight.Wing.ToUpperInvariant(), Theme.Accent) + "  ·  " + members.Count + " airborne" +
                (waiting > 0 ? "  ·  " + waiting + " still to launch, joining on the lead" : "") +
                "  ·  orders go to the whole wing", Theme.TextMuted);
            Flight lead = Wings.LeadOf(flight);
            foreach (Flight member in members)
            {
                Flight shown = member;
                Button row = s.Row("    " + member.Name + "  ·  " + (member == lead ? "lead · " + ShortTask(member) : ShortTask(member)) +
                    "  ·  " + member.FuelPercent.ToString("0") + "%  ·  " + member.StoresSummary, () => OpenFlight(shown));
                row.image.color = member == flight ? Theme.AccentFill : Theme.Dim(FlightIcons.For(member), 0.18f);
            }
        }

        private static List<string> JoinableWings(Flight flight)
        {
            var result = new List<string>();
            foreach (string wing in Wings.Names())
                if (wing != flight.Wing && Wings.Members(wing).Count < LaunchQueue.MaxWing) result.Add(wing);
            return result;
        }

        private void JoinWingPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  join a wing");
            foreach (string wing in JoinableWings(flight))
            {
                string chosen = wing;
                List<Flight> members = Wings.Members(wing);
                s.Row(wing + "  ·  " + members.Count + " aircraft  ·  " + members[0].TypeName, () =>
                {
                    Wings.Join(flight, chosen);
                    CommandState.Say(flight.Name + " · joining " + chosen);
                    s.Show(x => FlightPage(x, flight));
                });
            }
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        // A flight whose aircraft is gone has nothing left to order.
        private static bool Alive(Surface s, Flight flight)
        {
            if (flight != null && flight.Aircraft != null && !flight.Aircraft.disabled) return true;
            if (CommandState.SelectedFlight == flight) CommandState.SelectedFlight = null;
            s.Title("FLIGHT LOST");
            s.Info("This flight is no longer flying.", Theme.TextMuted);
            return false;
        }

        private void RenamePage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  callsign");
            s.Field(flight.Label, value =>
            {
                FlightOrders.Rename(flight, value);
                CommandState.Say(flight.TypeName + " is now " + flight.Name);
                s.Show(x => FlightPage(x, flight));
            });
            s.Info("It shows on the map, in the hover card and in the kill feed, as a player's name does");
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        // Another group to escort: fly cover on it, retaliate on locks, and
        // intercept missiles fired at it.
        private void EscortPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            List<Flight> mine = Wings.Group(flight);
            s.Title((Wings.LeadOf(flight).Wing ?? flight.Name).ToUpperInvariant() + "  ·  escort");
            s.Info("Flies cover on it, attacks radars that lock it, and fires on missiles fired at it.", Theme.TextMuted);
            var seen = new HashSet<string>();
            foreach (Flight other in FlightOrders.All())
            {
                if (mine.Contains(other)) continue;
                string key = other.Wing ?? other.Name;
                if (!seen.Add(key)) continue;
                Flight chosen = other;
                int size = other.Wing != null ? Wings.Members(other.Wing).Count : 1;
                s.Row(key + "  ·  " + size + "× " + other.TypeName + "  ·  " + ShortTask(Wings.LeadOf(other)), () =>
                {
                    Wings.Escort(flight, chosen);
                    CommandState.Say((Wings.LeadOf(flight).Wing ?? flight.Name) + " · escorting " + key);
                    s.Show(x => FlightPage(x, flight));
                });
            }
            if (seen.Count == 0) s.Info("No other flight to escort.", Theme.TextMuted);
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        // Keep company with a task force: station on its guide, following it.
        private void CoverForcePage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  cover a task force");
            foreach (TaskForce force in TaskForces.All)
            {
                if (force.Guide == null) continue;
                TaskForce chosen = force;
                s.Row(force.Name + "  ·  guide " + ShipNames.Of(force.Guide) + "  " +
                    UiKit.Tint(ShipNames.TypeOf(force.Guide), Theme.TextMuted) + "  ·  " + force.Count + " ships", () =>
                    {
                        WingOrders.Station(flight, chosen.Guide);
                        CommandState.Say(flight.Name + " · covering " + chosen.Name);
                        s.Show(x => FlightPage(x, flight));
                    });
            }
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        private void WingNamePage(Surface s, Flight flight)
        {
            if (!Alive(s, flight) || flight.Wing == null) { s.Show(x => FlightPage(x, flight)); return; }
            string wing = flight.Wing;
            s.Title(wing.ToUpperInvariant() + "  ·  wing name");
            s.Field(wing, value =>
            {
                if (Wings.Rename(wing, value, out string reason))
                    CommandState.Say(wing + " is now " + flight.Wing + " · members renamed");
                else if (reason != null) CommandState.Say(reason);
                s.Show(x => FlightPage(x, flight));
            });
            s.Info("Members take it with their number: " + wing + "-1, " + wing + "-2…", Theme.TextMuted);
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        // The strike plan, while one is being put together: its targets in
        // order, each with its weapon, whether it looks like one pass, and
        // the button that sends it. Then any strike list being flown.
        private void StrikePlanSection(Surface s, Flight flight)
        {
            List<StrikeItem> planned = StrikePlans.PlanOf(flight);
            bool planning = CommandState.StrikePlanning != null && CommandState.StrikePlanning == (Wings.LeadOf(flight) ?? flight);
            Button planner = s.Row((planning ? "STRIKE PLANNER OPEN" : "Strike planner…") + "  ·  " +
                (planned.Count > 0 ? planned.Count + " target(s) planned" : "click enemies to build a strike"), () => OpenStrikePlanner(flight));
            if (planning || planned.Count > 0) Surface.Edge(planner, FlightIcons.Fighting);
            if (flight.StrikeList.Count > 0)
            {
                s.Info(UiKit.Tint("STRIKE LIST  ·  " + flight.StrikeList.Count + " to go", FlightIcons.Fighting), Theme.Text);
                foreach (StrikeItem item in flight.StrikeList)
                {
                    bool now = item.Target == flight.Target;
                    int closing = ShotDisciplinePatch.Closing(flight.Aircraft != null ? flight.Aircraft.NetworkHQ : null, item.Target);
                    s.Info((now ? "▸ " : "   ") + ContactName(item.Target) + (closing > 0 ? "  ·  " + closing + " missile(s) closing" : "") +
                        (item.Saturate ? "  ·  " + UiKit.Tint("SATURATION", FlightIcons.Fighting) : string.IsNullOrEmpty(item.Weapon) ? "" : "  ·  " + WeaponLabel(flight, item.Weapon)), now ? Theme.Text : Theme.TextMuted);
                }
            }
        }

        // ---- the strike planner ---------------------------------------------

        // A window of its own. While it is open the map builds the plan: a
        // click on an enemy (left on the map, right anywhere) adds it, a
        // click on one already planned takes it off, and nothing else is
        // ordered -- no strike sent by a slip of the mouse. The status line
        // says so the whole time. Authorising or closing it ends planning.
        internal void OpenStrikePlanner(Flight flight)
        {
            Ensure();
            Flight lead = Wings.LeadOf(flight) ?? flight;
            if (CommandState.SelectedKey != null) CommandState.SelectedKey = null;
            CommandState.StrikePlanning = lead;
            Surface window = Window("strike");
            bool wasOpen = window.IsOpen;
            window.Show(x => StrikePlannerPage(x, lead));
            if (!wasOpen)
            {
                Vector2 at = DropUp(window, ToolFor("air"));
                if (windows.TryGetValue("flight", out Surface fw) && fw.IsOpen)
                {
                    Vector2 f = fw.Panel.anchoredPosition;
                    float x = f.x - window.Width - 8f;
                    if (x < 8f) x = f.x + fw.Width + 8f;
                    at = new Vector2(x, f.y);
                }
                window.Place(at);
            }
            CommandState.Say("STRIKE PLANNING MODE ACTIVE · " + (lead.Wing ?? lead.Name) + " · click enemies to add or remove them");
        }

        // The planner's tabs: the wing being planned, and every other lead
        // with a plan waiting, in a steady order.
        private static List<Flight> PlannedLeads(Flight current)
        {
            var leads = new List<Flight>();
            foreach (Flight f in FlightOrders.All())
            {
                Flight lead = Wings.LeadOf(f) ?? f;
                if (leads.Contains(lead)) continue;
                if (lead == current || StrikePlans.PlanOf(lead).Count > 0) leads.Add(lead);
            }
            if (current != null && !leads.Contains(current)) leads.Add(current);
            leads.Sort((a, b) => string.CompareOrdinal(a.Wing ?? a.Name, b.Wing ?? b.Name));
            return leads;
        }

        internal void RefreshStrikePlanner()
        {
            if (CommandState.StrikePlanning == null || !windows.TryGetValue("strike", out Surface window) || !window.IsOpen) return;
            Flight lead = CommandState.StrikePlanning;
            window.Show(x => StrikePlannerPage(x, lead));
        }

        private void StrikePlannerPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) { CommandState.StrikePlanning = null; return; }
            CommandState.StrikePlanning = flight;
            s.Title("STRIKE PLANNER");
            s.Info(UiKit.Tint("STRIKE PLANNING MODE ACTIVE", FlightIcons.Fighting) +
                "  ·  click enemies on the map to add or remove them from the selected tab's plan  ·  other map orders are paused until this closes", Theme.TextMuted);

            // A tab a plan: every wing with targets planned and not yet sent,
            // and the one being planned now. Plans wait, armed, for the go:
            // AUTHORIZE ALL sends every one of them at once.
            List<Flight> plans = PlannedLeads(flight);
            int targetsAll = 0;
            foreach (Flight lead in plans) targetsAll += StrikePlans.PlanOf(lead).Count;
            int ready = plans.FindAll(l => StrikePlans.PlanOf(l).Count > 0).Count;
            if (ready > 0)
            {
                Button all = s.Row("AUTHORIZE ALL  ·  " + ready + " plan(s), " + targetsAll + " target(s), together", () =>
                {
                    var said = new List<string>();
                    foreach (Flight lead in PlannedLeads(flight))
                        if (StrikePlans.PlanOf(lead).Count > 0) said.Add(StrikePlans.Authorize(lead));
                    s.Close();
                    CommandState.Say("GO · " + said.Count + " strike(s) authorised · " + string.Join(" · ", said.ToArray()));
                });
                all.image.color = Theme.Dim(FlightIcons.Fighting, 0.6f);
            }
            if (plans.Count > 1)
            {
                string[] tabs = new string[plans.Count];
                for (int t = 0; t < plans.Count; t++)
                    tabs[t] = (plans[t].Wing ?? plans[t].Name) + " (" + StrikePlans.PlanOf(plans[t]).Count + ")";
                Button[] bar = s.Group(tabs, t =>
                {
                    Flight pick = plans[t];
                    s.Show(x => StrikePlannerPage(x, pick));
                });
                int at = plans.IndexOf(flight);
                if (at >= 0) bar[at].image.color = Theme.AccentFill;
            }
            s.Info(UiKit.Tint((flight.Wing != null ? flight.Wing + " (wing)" : flight.Name).ToUpperInvariant(), FlightIcons.Fighting) +
                "  ·  " + flight.TypeName, Theme.Text);
            List<StrikeItem> plan = StrikePlans.PlanOf(flight);
            if (plan.Count == 0) s.Info("No targets yet.", Theme.TextMuted);
            if (plan.Count > 0)
            {
                StrikePlans.Needs(flight, out int wanted, out int carried);
                int passes = StrikePlans.Passes(flight, out string why);
                var unreached = new HashSet<StrikeItem>();
                List<StrikePlans.Shortfall> shortfalls = StrikePlans.Check(flight, unreached);
                int perTarget = flight.MissilesPerTarget;
                s.Info(UiKit.Tint("STRIKE PLAN  ·  " + plan.Count + " target(s)", FlightIcons.Fighting) +
                    "  ·  " + (perTarget > 0 ? UiKit.Tint(perTarget + "× PER TARGET", perTarget > 1 ? FlightIcons.Attention : Theme.Text) : "auto per target") +
                    (wanted > 0 ? "  ·  " + wanted + " of " + carried + " guided rounds" : ""), Theme.Text);
                // Rounds per target for guided rounds, the whole wing's -- the
                // same setting as on the rules page. A gun runs passes until
                // the target is down; this does not apply to it.
                PerTargetStepper(s, flight, () => s.Show(x => StrikePlannerPage(x, flight)));
                if (shortfalls.Count > 0)
                {
                    foreach (StrikePlans.Shortfall f in shortfalls)
                        s.Info(UiKit.Tint("CAN'T COMPLETE  ·  ", Theme.Bad) + StrikePlans.Describe(f), Theme.Text);
                    if (perTarget != 1 && StrikePlans.OneEachFits(flight))
                        s.Row("Set 1 per target  ·  every target gets a round", () =>
                        {
                            WingOrders.SetMissilesPerTarget(flight, 1);
                            CommandState.Say(flight.Name + " · 1 guided round per target");
                            s.Show(x => StrikePlannerPage(x, flight));
                        });
                }
                else
                    s.Info(passes <= 1 ? UiKit.Tint("Looks possible in one pass", Theme.Good)
                        : UiKit.Tint("About " + passes + " passes", FlightIcons.Attention) + (why.Length > 0 ? "  ·  " + why : ""), Theme.TextMuted);
                for (int i = 0; i < plan.Count; i++)
                {
                    StrikeItem item = plan[i];
                    string weapon = PlanLabel(flight, item);
                    if (!item.Saturate && GunItem(flight, item)) weapon += "  ·  passes until it's down";
                    bool left = unreached.Contains(item);
                    Button row = s.Row((i + 1) + ".  " + ContactName(item.Target) + "  ·  " + DistanceTo(flight, item.Target) + "  ·  " + weapon +
                        (left ? "  ·  " + UiKit.Tint("NO ROUNDS LEFT", Theme.Bad) : ""),
                        () => s.Show(x => PlanWeaponPage(x, flight, item)), "✕", () =>
                        {
                            StrikePlans.Remove(flight, item);
                            s.Show(x => StrikePlannerPage(x, flight));
                        }, out _);
                    Surface.Edge(row, left ? Theme.Bad : FlightIcons.Fighting);
                }
                Button go = s.Row("AUTHORIZE STRIKE  ·  this plan only", () =>
                {
                    string said = StrikePlans.Authorize(flight);
                    // Other plans still waiting: on to the next tab; none, planning over.
                    Flight next = PlannedLeads(null).Find(l => l != flight && StrikePlans.PlanOf(l).Count > 0);
                    if (next != null) s.Show(x => StrikePlannerPage(x, next));
                    else s.Close();
                    CommandState.Say(said);
                });
                go.image.color = Theme.Dim(FlightIcons.Fighting, 0.45f);
                s.Row("Clear the plan", () => { StrikePlans.Clear(flight); s.Show(x => StrikePlannerPage(x, flight)); });
            }
            s.Row("Close the planner  ·  plan kept", () => s.Close());
        }

        // Guided rounds per target: Auto, or a count stepped up and down --
        // as many as the wing carries, not only one to four.
        private const int MaxPerTarget = 30;
        private static void PerTargetStepper(Surface s, Flight flight, System.Action refresh)
        {
            int now = flight.MissilesPerTarget;
            // Short labels: six equal buttons share the row, and "Per target:
            // auto" or "12 per target" spilled out of theirs on both sides.
            s.Info("Guided rounds per target  ·  " + (now > 0 ? now.ToString() : "auto"), Theme.TextMuted);
            Button[] row = s.Group(new[] { "Auto", "−5", "−", now > 0 ? now.ToString() : "—", "+", "+5" }, i =>
            {
                int next = now;
                if (i == 0) next = 0;
                else if (i == 1) next = Mathf.Max(now - 5, 0);
                else if (i == 2) next = Mathf.Max(now - 1, 0);
                else if (i == 4) next = Mathf.Min(Mathf.Max(now, 0) + 1, MaxPerTarget);
                else if (i == 5) next = Mathf.Min(Mathf.Max(now, 0) + 5, MaxPerTarget);
                else return;
                WingOrders.SetMissilesPerTarget(flight, next);
                CommandState.Say(flight.Name + " · " + (next == 0 ? "rounds per target automatic" : next + " guided round(s) per target"));
                refresh();
            });
            row[now > 0 ? 3 : 0].image.color = Theme.AccentFill;
        }

        private void PlanWeaponPage(Surface s, Flight flight, StrikeItem item)
        {
            if (!Alive(s, flight)) return;
            s.Title("ATTACK ON " + ContactName(item.Target).ToUpperInvariant());
            s.Row("Back to the planner", () => s.Show(x => StrikePlannerPage(x, flight)));
            // How: an ordinary attack with one weapon (at the per-target
            // rounds), or a saturation -- everything chosen, from every
            // aircraft carrying it, at this one target.
            Button[] how = s.Group(new[] { "One weapon", "SATURATION" }, i =>
            {
                item.Saturate = i == 1;
                s.Show(x => PlanWeaponPage(x, flight, item));
            });
            how[item.Saturate ? 1 : 0].image.color = item.Saturate ? Theme.Dim(FlightIcons.Fighting, 0.6f) : Theme.AccentFill;

            // Every weapon the wing carries, once, with the rounds across it.
            var rounds = new Dictionary<string, int>();
            var infos = new Dictionary<string, WeaponInfo>();
            var turrets = new HashSet<string>();
            foreach (Flight member in Wings.Group(Wings.LeadOf(flight) ?? flight))
                foreach (WeaponStation station in FlightOrders.ArmedStations(member.Aircraft))
                {
                    string key = FlightOrders.WeaponKey(station.WeaponInfo);
                    rounds.TryGetValue(key, out int n);
                    rounds[key] = n + station.Ammo;
                    infos[key] = station.WeaponInfo;
                    if (station.HasTurret()) turrets.Add(key);
                }

            if (item.Saturate)
            {
                s.Info("Every round of the ticked weapons, from every aircraft in the wing carrying them, at this target. " +
                    "None ticked: every guided anti-surface weapon aboard.", Theme.TextMuted);
                foreach (KeyValuePair<string, WeaponInfo> entry in infos)
                {
                    WeaponInfo info = entry.Value;
                    if (!(info.missile || info.glideBomb) || info.bomb) continue;
                    bool ticked = item.Weapons.Contains(entry.Key);
                    float worth = WeaponOrders.Opportunity(info, item.Target);
                    Button row = s.Row((ticked ? "✓  " : "     ") + info.weaponName + "  ·  " + rounds[entry.Key] + " in the wing  ·  " +
                        (worth > 0.01f ? "effective " + worth.ToString("0.00") : "poor match"), () =>
                        {
                            if (!item.Weapons.Remove(entry.Key)) item.Weapons.Add(entry.Key);
                            s.Show(x => PlanWeaponPage(x, flight, item));
                        });
                    if (ticked) row.image.color = Theme.AccentFill;
                    if (worth <= 0.01f) row.GetComponentInChildren<Text>().color = Theme.TextMuted;
                }
                int total = 0;
                foreach (int n in StrikePlans.SaturationLoad(flight, item).Values) total += n;
                s.Info(UiKit.Tint(total + " round(s) at " + ContactName(item.Target), total > 0 ? FlightIcons.Fighting : Theme.Bad), Theme.Text);
                Button together = s.Row(item.Together ? "Launch together  ·  hold at range until the wing is ready (90 s at most)"
                                                      : "Launch as each aircraft gets there", () =>
                {
                    item.Together = !item.Together;
                    s.Show(x => PlanWeaponPage(x, flight, item));
                });
                if (item.Together) together.image.color = Theme.AccentFill;
                s.Info("Missiles hold together; glide bombs go on their own release cue.", Theme.TextMuted);
                s.Row("Done", () => s.Show(x => StrikePlannerPage(x, flight)));
                return;
            }

            Button auto = s.Row("Best available  ·  let the flight choose", () => { item.Weapon = null; s.Show(x => StrikePlannerPage(x, flight)); });
            if (string.IsNullOrEmpty(item.Weapon)) auto.image.color = Theme.AccentFill;
            foreach (KeyValuePair<string, WeaponInfo> entry in infos)
            {
                WeaponInfo info = entry.Value;
                float worth = WeaponOrders.Opportunity(info, item.Target);
                Button row = s.Row(info.weaponName + (turrets.Contains(entry.Key) ? " (TURRET, gunship pass)" : "") + "  ·  " + rounds[entry.Key] + " in the wing  ·  " +
                    (worth > 0.01f ? "effective " + worth.ToString("0.00") : "poor match"), () =>
                    {
                        item.Weapon = entry.Key;
                        s.Show(x => StrikePlannerPage(x, flight));
                    });
                if (item.Weapon == entry.Key) row.image.color = Theme.AccentFill;
                if (worth <= 0.01f) row.GetComponentInChildren<Text>().color = Theme.TextMuted;
            }
        }

        // A plan item flown with a gun (named, or the best available being one).
        private static bool GunItem(Flight flight, StrikeItem item)
        {
            WeaponStation station = !string.IsNullOrEmpty(item.Weapon) ? FlightOrders.NamedStation(flight.Aircraft, item.Weapon)
                : FlightOrders.BestStationFor(flight.Aircraft, item.Target);
            return station?.WeaponInfo != null && station.WeaponInfo.gun;
        }

        // The plan row's weapon column: the weapon, or the saturation's load.
        private static string PlanLabel(Flight flight, StrikeItem item)
        {
            if (!item.Saturate) return string.IsNullOrEmpty(item.Weapon) ? "best available" : WeaponLabel(flight, item.Weapon);
            var parts = new List<string>();
            int total = 0;
            foreach (KeyValuePair<string, int> entry in StrikePlans.SaturationLoad(flight, item)) { parts.Add(entry.Value + "× " + entry.Key); total += entry.Value; }
            return UiKit.Tint("SATURATION", FlightIcons.Fighting) + " " + total + " rds" + (parts.Count > 0 ? " (" + string.Join(", ", parts.ToArray()) + ")" : "") +
                (item.Together ? " · together" : "");
        }

        private static string WeaponLabel(Flight flight, string weapon)
        {
            foreach (Flight member in Wings.Group(Wings.LeadOf(flight) ?? flight))
            {
                WeaponStation station = FlightOrders.NamedStation(member.Aircraft, weapon);
                if (station != null) return station.WeaponInfo.weaponName;
            }
            return weapon + " (none left)";
        }

        private static string ContactName(Unit unit) =>
            unit == null ? "?" : unit is Ship ship && ShipNames.IsNamed(ship) ? ShipNames.Of(ship) : unit.definition?.unitName ?? unit.name;

        private static string DistanceTo(Flight flight, Unit unit)
        {
            if (flight?.Aircraft == null || unit == null) return "";
            FactionHQ hq = flight.Aircraft.NetworkHQ;
            GlobalPosition at = hq != null && hq.TryGetKnownPosition(unit, out GlobalPosition known) ? known : unit.GlobalPosition();
            return UnitConverter.DistanceReading(FastMath.Distance(at, flight.Aircraft.GlobalPosition()));
        }

        private void FlightRoePage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  rules of engagement");
            string[] detail =
            {
                "never fights · still evades incoming",
                "fights back at whatever shoots at it",
                "engages hostiles in reach, then resumes"
            };
            for (int i = 0; i < 3; i++)
            {
                var roe = (FlightRoe)i;
                Button row = s.Row(FlightOrders.Describe(roe) + "  ·  " + detail[i], () =>
                {
                    WingOrders.SetRoe(flight, roe);
                    CommandState.Say(flight.Name + " · " + FlightOrders.Describe(roe));
                    s.Show(x => FlightPage(x, flight));
                });
                if (flight.Roe == roe) row.image.color = Theme.AccentFill;
            }
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        private void CargoPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  cargo");

            // These ask for a zone; they do not order a delivery. The order is
            // placed by the map click that answers them.
            bool plane = FixedWingDrops.CanAirdrop(flight.Aircraft);
            if (!plane)
            {
                Button land = s.Row("LAND AT A POINT  ·  troops and vehicles get out",
                    () => AskForZone(flight, airdrop: false));
                if (Chosen(flight, false)) land.image.color = Theme.AccentFill;
            }
            Button drop = s.Row("AIRDROP AT A POINT  ·  parachute pass, no landing",
                () => AskForZone(flight, airdrop: true));
            if (Chosen(flight, true)) drop.image.color = Theme.AccentFill;
            Button line = s.Row("AIRDROP ALONG A LINE  ·  right-click its start, then its end", () =>
            {
                if (!FlightOrders.CanDeliver(flight.Aircraft))
                {
                    CommandState.Say(flight.Name + " · " + FlightOrders.WhyNoDelivery(flight.Aircraft));
                    return;
                }
                CommandState.AwaitingCargoZone = null;
                CommandState.AwaitingDropLine = flight;
                CommandState.DropLineStart = null;
                CommandState.Say(flight.Name + " · right-click the start of the drop line");
                s.Show(x => CargoPage(x, flight));
            });
            if (CommandState.AwaitingDropLine == flight || flight.HasDropLine) line.image.color = Theme.AccentFill;

            s.Info(CommandState.AwaitingCargoZone == flight
                ? UiKit.Tint("WAITING FOR A ZONE  ·  right-click the map", Theme.Accent)
                : plane ? "A fixed-wing transport delivers by parachute"
                : "Landing is what takes an objective: troops have to get out");

            s.Row("Deliver at " + flight.HomeName, () =>
            {
                if (flight.Home != null)
                {
                    WingOrders.Deliver(flight, flight.HomePosition, flight.Airdrop);
                    CommandState.Say(flight.Name + " · returning cargo to " + flight.HomeName);
                }
                s.Show(x => FlightPage(x, flight));
            });
            s.Row("Cancel the delivery", () =>
            {
                CommandState.AwaitingCargoZone = null;
                FlightOrders.BreakOff(flight);
                CommandState.Say(flight.Name + " · delivery cancelled");
                s.Show(x => FlightPage(x, flight));
            });
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        private static void AskForZone(Flight flight, bool airdrop)
        {
            // Refuse at the button rather than at the map click, so the answer
            // arrives before the work of picking a place for it.
            if (!FlightOrders.CanDeliver(flight.Aircraft))
            {
                CommandState.Say(flight.Name + " · " + FlightOrders.WhyNoDelivery(flight.Aircraft));
                return;
            }
            // An aeroplane can only drop.
            if (FixedWingDrops.CanAirdrop(flight.Aircraft)) airdrop = true;
            CommandState.AskForCargoZone(flight, airdrop);
            CommandState.Say(flight.Name + (airdrop
                ? " · right-click the map for the drop zone"
                : " · right-click the map where it should land"));
        }

        // Which kind of delivery this flight is set for: what has been asked
        // for while a zone is still wanted, what was ordered once one is.
        private static bool Chosen(Flight flight, bool airdrop) =>
            CommandState.AwaitingCargoZone == flight
                ? CommandState.AwaitingAirdrop == airdrop
                : flight.Mode == FlightMode.Cargo && flight.Airdrop == airdrop;

        private void AltitudePage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  altitude");
            float[] metres = { 100f, 200f, 300f, 600f, 1500f, 3000f, 6000f, 8000f, 10000f, 12000f };
            bool helicopter = flight.Aircraft != null && flight.Aircraft.autopilot is AutopilotHelo;
            foreach (float height in metres)
            {
                if (helicopter && height > 6000f) continue;   // well past any helicopter's ceiling
                float chosen = height;
                Button row = s.Row(UnitConverter.AltitudeReading(height) + (height < 400f ? "  ·  terrain following" : ""), () =>
                {
                    WingOrders.SetAltitude(flight, chosen);
                    s.Show(x => FlightPage(x, flight));
                });
                Flight heightOf = flight.Mode == FlightMode.Formation ? Wings.LeadOf(flight) : flight;
                if (Mathf.Abs(heightOf.Altitude - height) < 1f) row.image.color = Theme.AccentFill;
            }
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        private void RadiusPage(Surface s, Flight flight)
        {
            if (!Alive(s, flight)) return;
            CommandState.SelectedFlight = flight;
            s.Title(flight.Name.ToUpperInvariant() + "  ·  task area radius");
            float[] metres = { 2000f, 4000f, 6000f, 8000f, 16000f, 28000f, 45000f };
            foreach (float radius in metres)
            {
                float chosen = radius;
                Button row = s.Row(UnitConverter.DistanceReading(radius), () =>
                {
                    WingOrders.SetOrbitRadius(flight, chosen);
                    s.Show(x => FlightPage(x, flight));
                });
                if (Mathf.Abs(flight.OrbitRadius - radius) < 1f) row.image.color = Theme.AccentFill;
            }
            s.Row("Back", () => s.Show(x => FlightPage(x, flight)));
        }

        // ---- the flight deck -------------------------------------------------

        private static float Allocation() =>
            GameManager.GetLocalPlayer<NuclearOption.Networking.Player>(out var player) && player != null
                ? player.Allocation : 0f;

        private void DeckPage(Surface s)
        {
            Airbase field = CommandState.Airfield;
            if (field == null)
            {
                s.Title("FLIGHT DECK");
                s.Info("This ship has no flight deck.", Theme.TextMuted);
                s.Row("Back to air operations", () => s.Show(AirPage));
                return;
            }
            DeckAircraft[] available = CarrierOps.Available(field);
            Airfields.Hangars(field, out int ready, out int busy);
            bool ownFunds = Settings.LaunchCostFromAllocation.Value;

            s.Title((CommandState.Base != null ? "FIELD" : "FLIGHT DECK") + "  ·  " + ready + " free" + (busy > 0 ? ", " + busy + " working" : "") +
                (ownFunds ? "  ·  " + Allocation().ToString("0") + " available" : ""));
            s.Info(Airfields.Inventory(field), Theme.TextMuted);

            Button funding = s.Row(ownFunds
                ? "FUNDING  ·  you pay for airframes not in reserve"
                : "FUNDING  ·  the faction pays for everything",
                () => Settings.LaunchCostFromAllocation.Value = !Settings.LaunchCostFromAllocation.Value);
            if (ownFunds) funding.image.color = Theme.AccentFill;

            if (available.Length == 0) s.Info("Nothing here can be launched just now.", Theme.TextMuted);
            foreach (DeckAircraft airframe in available)
            {
                DeckAircraft chosen = airframe;
                // Free for this airframe specifically: a helicopter wants a
                // helipad, a jet a hangar, and one being free says nothing
                // about the other.
                bool spare = field.CanSpawnAircraft(airframe.Definition);
                bool affordable = airframe.InReserve || !ownFunds || Allocation() >= airframe.Price;
                Button entry = s.Row(airframe.Name + "  ·  " +
                    (airframe.InReserve ? "in reserve  ·  no cost"
                        : ownFunds ? airframe.Price.ToString("0") + " from your allocation"
                        : "purchase " + airframe.Price.ToString("0")) +
                    (spare ? "" : "  ·  none of its hangars free") +
                    (affordable ? "" : "  ·  cannot afford"), () =>
                    {
                        plan = CarrierOps.PlanFor(chosen.Definition);
                        suggestion = null;
                        s.Show(LoadoutPage);
                    });
                if (!spare || !affordable) entry.GetComponentInChildren<Text>().color = Theme.TextMuted;
            }
            List<LaunchQueue.Entry> queued = LaunchQueue.For(field);
            if (queued.Count > 0)
            {
                s.Info("WAITING FOR A HANGAR  ·  " + queued.Count, Theme.Accent);
                foreach (LaunchQueue.Entry entry in queued)
                    s.Info("    " + entry.Callsign + "  ·  " + entry.Plan.Definition.unitName, Theme.TextMuted);
                Button cancel = s.Row("Cancel the queued launches", () =>
                    CommandState.Say(LaunchQueue.Cancel(field) + " queued launch(es) cancelled"));
                cancel.image.color = Theme.Dim(Theme.Bad, 0.4f);
            }
            s.Row("Back to air operations", () => s.Show(AirPage));
        }

        // Every station listed individually. No presets: a named profile is
        // exactly what picks the wrong weapons.
        private void LoadoutPage(Surface s)
        {
            if (plan == null) { s.Show(DeckPage); return; }
            Callsigns.Refresh(CommandState.Hq, plan);
            int armed = 0;
            foreach (LoadoutStation st in plan.Stations) if (st.Selected != null) armed++;
            s.Title((plan.Callsign ?? plan.Definition.unitName).ToUpperInvariant() + "  ·  " +
                plan.Definition.unitName + "  ·  " + (armed > 0 ? armed + " station(s) set" : "clean"));
            foreach (LoadoutStation station in plan.Stations)
            {
                LoadoutStation shown = station;
                // A station something else leaves unusable is shown, greyed and
                // closed, the way the game's own loadout screen does.
                LoadoutStation blocker = plan.BlockedBy(station);
                if (blocker != null)
                {
                    Button closed = s.Row(station.Name + "   ·   " + UiKit.Tint("blocked by " + blocker.Name, Theme.TextFaint),
                        () => CommandState.Say(shown.Name + " · unusable while " + blocker.Name + " is loaded"));
                    closed.GetComponentInChildren<Text>().color = Theme.TextFaint;
                    continue;
                }
                Button row = s.Row(station.Name + "   ·   " + station.SelectedName, () => s.Show(x => StationPage(x, shown)));
                if (station.Selected == null) row.GetComponentInChildren<Text>().color = Theme.TextMuted;
            }
            // Internal fuel is 100%; external tanks carry it above that.
            float internalFuel = TakeoffCheck.InternalCapacity(plan.Definition);
            float externalFuel = TakeoffCheck.ExternalFuel(plan);
            s.Row("Fuel  ·  " + (plan.Fuel * 100f).ToString("0") + "%" + (externalFuel > 0f && internalFuel > 0f
                ? "  ·  " + ((internalFuel + externalFuel) * plan.Fuel / internalFuel * 100f).ToString("0") + "% with external tanks"
                : ""), () => s.Show(FuelPage));
            // How many go up with this loadout. More than one is a wing, and
            // they launch one after another as hangars come free.
            s.Info(plan.Count > 1
                ? "Aircraft  ·  a wing of " + plan.Count + ", launched as hangars free up"
                : "Aircraft  ·  a single aircraft", Theme.TextMuted);
            Button[] counts = s.Group(new[] { "1", "2", "3", "4" }, i => plan.Count = i + 1);
            counts[Mathf.Clamp(plan.Count, 1, LaunchQueue.MaxWing) - 1].image.color = Theme.AccentFill;
            s.Row(plan.Count > 1
                ? "Wing name  ·  " + (plan.Callsign ?? "none") + "  ·  members " + plan.Callsign + "-1 to -" + plan.Count
                : "Callsign  ·  " + (plan.Callsign ?? "none"), () => s.Show(CallsignPage));
            s.Row("Livery  ·  " + plan.LiveryName, () => s.Show(LiveryPage));
            // A launch leaves the window on the deck rather than closing it, so
            // a second can be sent straight after the first.
            // Whether this load gets off this deck, before anything is spent.
            TakeoffEstimate takeoff = TakeoffCheck.Estimate(plan, CommandState.Airfield);
            if (!string.IsNullOrEmpty(takeoff.Line)) s.Info(takeoff.Line, TakeoffColour(takeoff.Verdict));
            bool heavy = takeoff.Verdict == TakeoffVerdict.TooHeavy || takeoff.Verdict == TakeoffVerdict.OverMax;
            Button launch = s.Row((plan.Count > 1 ? "LAUNCH " + plan.Count + " × " + plan.Definition.unitName : "LAUNCH") +
                (heavy ? "  ·  anyway" : ""), () =>
            {
                CommandState.Say(LaunchQueue.Enqueue(CommandState.Airfield, plan));
                s.Show(DeckPage);
            });
            launch.image.color = heavy ? Theme.Dim(Theme.Bad, 0.45f) : Theme.Dim(Theme.Good, 0.35f);
            s.Row("Back to airframes", () => s.Show(DeckPage));
        }

        private void CallsignPage(Surface s)
        {
            if (plan == null) { s.Show(DeckPage); return; }
            s.Title(plan.Definition.unitName.ToUpperInvariant() + (plan.Count > 1 ? "  ·  wing name" : "  ·  callsign"));
            s.Field(plan.Callsign, value =>
            {
                value = (value ?? "").Trim();
                if (value.Length > 0) { plan.Callsign = value; plan.CallsignChosen = true; }
                suggestion = null;
                s.Show(LoadoutPage);
            });
            // One suggestion held while the page is up, so the name shown is
            // the name taken; "Another" draws the next for this faction and load.
            if (suggestion == null) suggestion = Callsigns.Suggest(CommandState.Hq, plan);
            s.Row("Use  ·  " + suggestion, () =>
            {
                plan.Callsign = suggestion;
                plan.CallsignChosen = true;
                suggestion = null;
                s.Show(LoadoutPage);
            });
            s.Row("Another suggestion", () => { suggestion = null; s.Show(CallsignPage); });
            s.Row("Back", () => { suggestion = null; s.Show(LoadoutPage); });
        }

        // The same list the game's own spawn screen offers for this airframe
        // and faction, workshop skins included.
        private void LiveryPage(Surface s)
        {
            if (plan == null) { s.Show(DeckPage); return; }
            s.Title(plan.Definition.unitName.ToUpperInvariant() + "  ·  livery");
            List<(LiveryKey key, string label)> options = CarrierOps.Liveries(plan.Definition, CommandState.Hq);
            if (options.Count == 0) s.Info("No liveries for this airframe.", Theme.TextMuted);
            foreach ((LiveryKey key, string label) option in options)
            {
                (LiveryKey key, string label) chosen = option;
                Button row = s.Row(option.label, () =>
                {
                    plan.Livery = chosen.key;
                    plan.LiveryName = chosen.label;
                    s.Show(LoadoutPage);
                });
                if (option.key.Equals(plan.Livery)) row.image.color = Theme.AccentFill;
            }
            s.Row("Back", () => s.Show(LoadoutPage));
        }

        private void FuelPage(Surface s)
        {
            float[] levels = { 0.25f, 0.5f, 0.75f, 1f };
            s.Title((plan?.Definition?.unitName ?? "Aircraft").ToUpperInvariant() + "  ·  fuel");
            foreach (float level in levels)
            {
                float chosen = level;
                Button row = s.Row((level * 100f).ToString("0") + "%" +
                    (level <= 0.25f ? "  ·  short legs, lighter" : level >= 1f ? "  ·  full" : ""), () =>
                    {
                        if (plan != null) plan.Fuel = chosen;
                        s.Show(LoadoutPage);
                    });
                if (plan != null && Mathf.Abs(plan.Fuel - level) < 0.01f) row.image.color = Theme.AccentFill;
            }
            s.Row("Back", () => s.Show(LoadoutPage));
        }

        private void StationPage(Surface s, LoadoutStation station)
        {
            s.Title(station.Name.ToUpperInvariant());
            Button empty = s.Row("Empty", () => { plan.Choose(station, null, out _); s.Show(LoadoutPage); });
            if (station.Selected == null) empty.image.color = Theme.AccentFill;
            foreach (WeaponMount option in station.Options)
            {
                if (!CarrierOps.Releasable(CommandState.Hq, option)) continue;
                WeaponMount mount = option;
                // The mount's own name usually says it all ("AGM-48 x2"); the
                // weapon and count only when it does not name the weapon.
                string detail = "";
                if (mount.info != null && !string.IsNullOrEmpty(mount.info.weaponName) &&
                    mount.mountName.IndexOf(mount.info.weaponName, System.StringComparison.OrdinalIgnoreCase) < 0)
                    detail = "  ·  " + mount.info.weaponName + (mount.ammo > 1 ? " ×" + mount.ammo : "");
                if (mount.radar) detail += "  ·  RADAR";
                if (mount.countermeasure) detail += "  ·  CM";
                if (mount.Cargo) detail += "  ·  CARGO";
                if (!CarrierOps.NuclearAllowed(plan, station, mount, CommandState.Airfield))
                {
                    if (station.Selected == mount) station.Selected = null;
                    Button locked = s.Row(mount.mountName + detail + "  ·  " + UiKit.Tint("NOT AUTHORISED", Theme.Bad),
                        () => CommandState.Say(mount.mountName + " · nuclear release not authorised"));
                    locked.GetComponentInChildren<Text>().color = Theme.TextFaint;
                    continue;
                }
                Button row = s.Row(mount.mountName + detail, () =>
                {
                    if (!plan.Choose(station, mount, out List<string> emptied))
                        CommandState.Say(station.Name + " · unusable while " + plan.BlockedBy(station)?.Name + " is loaded");
                    else if (emptied.Count > 0)
                        CommandState.Say(station.Name + " loaded · emptied " + string.Join(", ", emptied.ToArray()) + ", which it leaves unusable");
                    // A cargo bay still has to be filled: stay on its page.
                    if (station.IsCargoBay) s.Show(x => StationPage(x, station));
                    else s.Show(LoadoutPage);
                });
                if (station.Selected == mount) row.image.color = Theme.AccentFill;
            }
            if (station.IsCargoBay) CargoRows(s, station);
            s.Row("Back", () => s.Show(LoadoutPage));
        }

        // What the bay carries. Since the Unity 6 build a bay is loaded unit
        // by unit, inside its mass and floor space: a row aboard takes that
        // unit off, a row below puts one more on.
        private void CargoRows(Surface s, LoadoutStation station)
        {
            s.Info("CARGO  ·  " + UnitConverter.WeightReading(station.CargoMass) + " of " +
                UnitConverter.WeightReading(station.BayMassLimit) + (station.Cargo.Count == 0 ? "  ·  empty" : ""),
                station.Cargo.Count == 0 ? Theme.Warn : Theme.TextMuted);
            for (int i = 0; i < station.Cargo.Count; i++)
            {
                int index = i;
                UnitDefinition aboard = station.Cargo[i];
                Button row = s.Row("Aboard · " + aboard.unitName + "  ·  " + UnitConverter.WeightReading(aboard.mass) + "  ·  remove", () =>
                {
                    if (index < station.Cargo.Count) station.Cargo.RemoveAt(index);
                    s.Show(x => StationPage(x, station));
                });
                row.image.color = Theme.AccentFill;
            }
            List<UnitDefinition> choices = station.CargoChoices(CommandState.Hq, CommandState.Airfield);
            if (choices.Count == 0 && station.Cargo.Count == 0) s.Info("Nothing this bay can carry is available here.", Theme.TextMuted);
            foreach (UnitDefinition choice in choices)
            {
                UnitDefinition unit = choice;
                s.Row("Add · " + unit.unitName + "  ·  " + UnitConverter.WeightReading(unit.mass), () =>
                {
                    if (!station.AddCargo(unit)) CommandState.Say(unit.unitName + " · no room left in " + station.Name);
                    s.Show(x => StationPage(x, station));
                });
            }
        }

        private static Color TakeoffColour(TakeoffVerdict verdict) =>
            verdict == TakeoffVerdict.Ok ? Theme.Good
            : verdict == TakeoffVerdict.Marginal ? Theme.Warn
            : verdict == TakeoffVerdict.Unknown ? Theme.TextMuted : Theme.Bad;
    }
}
