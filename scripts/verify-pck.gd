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

	var text_paths := [
		"res://SpireTimeMachine/localization/zhs/main_menu_ui.json",
		"res://SpireTimeMachine/localization/eng/main_menu_ui.json",
		"res://SpireTimeMachine/data/patches/v0.114.0.json",
		"res://SpireTimeMachine/data/patches/v0.113.0.json",
		"res://SpireTimeMachine/data/patches/v0.111.1.json",
		"res://SpireTimeMachine/data/patches/v0.107.1.json",
		"res://SpireTimeMachine/data/patches/v0.103.2.json"
	]

	for p in text_paths:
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

	var image_paths := [
		"res://SpireTimeMachine/assets/legacy/cards/scare.png",
		"res://SpireTimeMachine/assets/legacy/cards/follow_through.png",
		"res://SpireTimeMachine/assets/legacy/cards/rapid_shot.png",
		"res://SpireTimeMachine/assets/legacy/cards/grapple.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/door_closed.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_scrutiny.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_hunger.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_grasp.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_boss_icon.png",
		"res://SpireTimeMachine/assets/legacy/monsters/doormaker/doormaker_boss_icon_outline.png",
		"res://SpireTimeMachine/assets/legacy/powers/hunger_power.png",
		"res://SpireTimeMachine/assets/legacy/powers/scrutiny_power.png",
		"res://SpireTimeMachine/assets/legacy/powers/grasp_power.png"
	]

	for img_path in image_paths:
		var exists := FileAccess.file_exists(img_path)
		var bytes := FileAccess.get_file_as_bytes(img_path) if exists else PackedByteArray()
		var img := Image.new()
		var decode_err := img.load_png_from_buffer(bytes) if bytes.size() > 0 else ERR_FILE_NOT_FOUND
		print("VERIFY_IMG %s => exists=%s | bytes=%d | size=%dx%d | err=%d" % [img_path, str(exists), bytes.size(), img.get_width(), img.get_height(), decode_err])
		if not exists or decode_err != OK or img.get_width() <= 0:
			push_error("Legacy PNG verification failed for: " + img_path)
			quit(5)
			return

	print("PCK_VERIFY_OK")
	quit(0)
