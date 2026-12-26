"""Laika-only bridge from UT's server checks to its reconstructed world.

UT 0.2.27 constructs a fresh CollectionState for each update, but does not pass
checked location IDs into it. Wrap the client update boundary to supply them
BEFORE the normal calculation. No tracker files, packets or server state are
modified; other games delegate to the original method untouched.
"""
from functools import wraps
import logging

GAME = "Laika: Aged Through Blood"


def bind_confirmed_checks(context):
    core = getattr(context, "tracker_core", None)
    if core is None:
        return
    world = core.get_current_world()
    if world is None or world.game != GAME:
        return
    # Never retain a previous slot's confirmation when connection state changes.
    world._laika_server_checked_locations = frozenset()
    if (getattr(context, "game", None) != GAME
            or getattr(context, "slot", None) is None
            or getattr(context, "team", None) is None
            or getattr(core, "slot", None) != context.slot
            or getattr(core, "team", None) != context.team
            or getattr(context, "disconnected_intentionally", False)):
        return
    # checked_locations comes from Connected/RoomUpdate, unlike pending local
    # locations_checked, ignored locations, manual items, or location reachability.
    world._laika_server_checked_locations = frozenset(
        getattr(context, "checked_locations", ()) or ())


def install_tracker_check_bridge(context_class=None):
    if context_class is None:
        try:
            from worlds.tracker.TrackerClient import TrackerGameContext
        except ImportError as exc:
            raise RuntimeError("Laika requires UT's TrackerGameContext for confirmed-check tracking") from exc
        context_class = TrackerGameContext
    original = getattr(context_class, "updateTracker", None)
    if not callable(original):
        raise RuntimeError("Unsupported UT version: TrackerGameContext.updateTracker is unavailable")
    if getattr(original, "_laika_confirmed_checks_bridge", False):
        return

    @wraps(original)
    def update_with_confirmed_checks(context, *args, **kwargs):
        bind_confirmed_checks(context)
        return original(context, *args, **kwargs)

    update_with_confirmed_checks._laika_confirmed_checks_bridge = True
    context_class.updateTracker = update_with_confirmed_checks
    logging.getLogger("Client").info(
        "Laika uses confirmed Flower and shop checks from the current room for tracking.")
