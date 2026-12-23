import asyncio
import inspect
import sys
import aiohttp  # noqa: F401
import certifi  # noqa: F401
import edge_tts  # noqa: F401
import edge_tts.util as _util


def _run():
    fn = getattr(_util, "main", None)
    if fn is None:
        from importlib.metadata import entry_points
        ep = next(e for e in entry_points(group="console_scripts") if e.name == "edge-tts")
        fn = ep.load()
    if inspect.iscoroutinefunction(fn):
        asyncio.run(fn())
    else:
        res = fn()
        if inspect.iscoroutine(res):
            asyncio.run(res)


if __name__ == "__main__":
    sys.exit(_run() or 0)
