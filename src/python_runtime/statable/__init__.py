"""StaTable runtime support.

Base classes and runtime used by controller_box.py generated from StaTable XML.
"""

from .controller_base import StaTableControllerBase
from .runtime import StaTableRuntime

__all__ = [
    "StaTableControllerBase",
    "StaTableRuntime",
]
