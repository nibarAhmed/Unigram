import ctypes
from ctypes import wintypes

import addonHandler
import globalPluginHandler
import globalVars
import inputCore
import keyboardHandler
import ui
from scriptHandler import script

addonHandler.initTranslation()

# These names are shared with GlobalHotkeyManager.cs in Unigram.
WINDOW_CLASS = "TelegramHiddenWindow"
READY_PROPERTY = "Unigram.VirtualBuffer"
MESSAGE_PREFIX = "Unigram."

# (Unigram's command name, description, whether holding the key repeats it)
COMMANDS = (
	("vb_prev_account", _("Previous account"), True),
	("vb_next_account", _("Next account"), True),
	("vb_prev_chat", _("Previous chat"), True),
	("vb_next_chat", _("Next chat"), True),
	("vb_first_chat", _("First chat"), True),
	("vb_last_chat", _("Last chat"), True),
	("vb_prev_message", _("Previous message"), True),
	("vb_next_message", _("Next message"), True),
	("vb_first_message", _("First message"), True),
	("vb_last_message", _("Last message"), True),
	("vb_quick_compose", _("Quick compose"), False),
	("vb_quick_reply", _("Quick reply"), False),
	("vb_open_link", _("Open link"), False),
	("vb_play_pause", _("Play or pause voice message"), False),
	("vb_cycle_speed", _("Cycle playback speed"), False),
	("vb_record_pause_resume", _("Record, pause or resume voice message"), False),
	("vb_send_recording", _("Send voice recording"), False),
	("vb_discard_recording", _("Discard voice recording"), False),
	("vb_show_window", _("Show or hide the Telegram window"), False),
	("vb_cycle_notification_mode", _("Cycle speech mode"), False),
)

# A separate instance, so these signatures don't affect NVDA's own user32.
_user32 = ctypes.WinDLL("user32")
_user32.FindWindowExW.argtypes = (wintypes.HWND, wintypes.HWND, wintypes.LPCWSTR, wintypes.LPCWSTR)
_user32.FindWindowExW.restype = wintypes.HWND
_user32.GetPropW.argtypes = (wintypes.HWND, wintypes.LPCWSTR)
_user32.GetPropW.restype = wintypes.HANDLE
_user32.RegisterWindowMessageW.argtypes = (wintypes.LPCWSTR,)
_user32.RegisterWindowMessageW.restype = wintypes.UINT
_user32.GetWindowThreadProcessId.argtypes = (wintypes.HWND, ctypes.POINTER(wintypes.DWORD))
_user32.AllowSetForegroundWindow.argtypes = (wintypes.DWORD,)
_user32.PostMessageW.argtypes = (wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)


def _findUnigram():
	hwnd = None
	while hwnd := _user32.FindWindowExW(None, hwnd, WINDOW_CLASS, None):
		if _user32.GetPropW(hwnd, READY_PROPERTY):
			return hwnd
	return None


def _send(command):
	hwnd = _findUnigram()
	if hwnd:
		# Windows only lets Unigram bring its composer to the front if NVDA passes the right on.
		pid = wintypes.DWORD()
		_user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
		_user32.AllowSetForegroundWindow(pid.value)
		if _user32.PostMessageW(hwnd, _user32.RegisterWindowMessageW(MESSAGE_PREFIX + command), 0, 0):
			return
	# Translators: Spoken when Unigram isn't running, or its virtual buffer is turned off.
	ui.message(_("Unigram's virtual buffer is not available"))


def _makeScript(command, description, repeats):
	def run(self, gesture):
		_send(command)

	run.__name__ = f"script_{command}"
	run.repeatsWhenHeld = repeats
	# Translators: The category of this add-on's commands in the Input Gestures dialog.
	return script(description=description, category=_("Unigram virtual buffer"))(run)


class GlobalPlugin(globalPluginHandler.GlobalPlugin):
	def __init__(self):
		super().__init__()
		inputCore.decide_executeGesture.register(self._decideExecuteGesture)

	def terminate(self):
		inputCore.decide_executeGesture.unregister(self._decideExecuteGesture)
		super().terminate()

	def _decideExecuteGesture(self, gesture):
		# NVDA runs a script again for every repeat of a held key, which would toggle recording on and off.
		# A key that is already trapped has not been released since it last ran one.
		if (
			isinstance(gesture, keyboardHandler.KeyboardInputGesture)
			and (gesture.vkCode, gesture.isExtended) in keyboardHandler.trappedKeys
		):
			return getattr(gesture.script, "repeatsWhenHeld", True)
		return True

	for _command in COMMANDS:
		locals()[f"script_{_command[0]}"] = _makeScript(*_command)
	del _command


# Secure screens get an empty plugin.
if globalVars.appArgs.secure:
	GlobalPlugin = globalPluginHandler.GlobalPlugin
