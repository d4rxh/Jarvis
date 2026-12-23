import runpy
import aiohttp  # noqa: F401
import certifi  # noqa: F401
import edge_tts  # noqa: F401
import edge_tts.__main__  # noqa: F401

if __name__ == "__main__":
    runpy.run_module("edge_tts", run_name="__main__")
