extends SceneTree

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() < 1:
		push_error("Missing pck path")
		quit(1)
		return

	var pck_path := args[0]
	var loaded := ProjectSettings.load_resource_pack(pck_path)
	if not loaded:
		push_error("ProjectSettings.load_resource_pack failed for: " + pck_path)
		quit(2)
		return

	var paths := [
		"res://SpireTimeMachine/localization/zhs/main_menu_ui.json",
		"res://SpireTimeMachine/localization/eng/main_menu_ui.json",
		"res://SpireTimeMachine/data/patches/v0.114.0.json",
		"res://SpireTimeMachine/data/patches/v0.113.0.json",
		"res://SpireTimeMachine/data/patches/v0.111.1.json"
	]

	for p in paths:
		var res_exists := ResourceLoader.exists(p)
		var file_exists := FileAccess.file_exists(p)
		var text := FileAccess.get_file_as_string(p)
		print("VERIFY %s => ResourceLoader=%s | FileAccess=%s | len=%d" % [p, str(res_exists), str(file_exists), text.length()])
		if not file_exists or text.length() == 0:
			push_error("PCK verification failed for: " + p)
			quit(3)
			return
		if p.find("/localization/") >= 0 and not res_exists:
			push_error("Localization must satisfy ResourceLoader.exists: " + p)
			quit(4)
			return

	print("PCK_VERIFY_OK")
	quit(0)
