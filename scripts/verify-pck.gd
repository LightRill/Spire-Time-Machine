extends SceneTree

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1:
		push_error("Expected path to a PCK")
		quit(1)
		return
	# Loose project files would otherwise mask missing packed entries.
	if DirAccess.dir_exists_absolute("res://SpireTimeMachine"):
		push_error("Verify from an empty project without loose mod resources")
		quit(2)
		return
	var inventory_path: String = get_script().resource_path.get_base_dir().path_join("pck-files.txt")
	var expected := FileAccess.get_file_as_string(inventory_path).strip_edges().split("\n", false)
	if expected.is_empty() or not ProjectSettings.load_resource_pack(args[0]):
		push_error("Cannot open the inventory or pack: " + args[0])
		quit(3)
		return
	var actual := _list_resources("res://SpireTimeMachine")
	if expected.size() != actual.size():
		push_error("Expected %d resources, found %d" % [expected.size(), actual.size()])
		quit(4)
		return
	for entry in expected:
		var path := "res://SpireTimeMachine/" + entry.strip_edges()
		if not actual.has(path) or not FileAccess.file_exists(path):
			push_error("Missing or duplicated packed path: " + path)
			quit(5)
			return
		actual.erase(path)
		if path.ends_with(".png"):
			var img := Image.new()
			var bytes := FileAccess.get_file_as_bytes(path)
			var err := img.load_png_from_buffer(bytes) if not bytes.is_empty() else ERR_FILE_CORRUPT
			print("VERIFY_IMG %s => bytes=%d | size=%dx%d | err=%d" % [path, bytes.size(), img.get_width(), img.get_height(), err])
			if err != OK or img.is_empty():
				push_error("Unreadable packed PNG: " + path)
				quit(6)
				return
		else:
			var parsed := JSON.new()
			if parsed.parse(FileAccess.get_file_as_string(path)) != OK or not parsed.data is Dictionary or parsed.data.is_empty():
				push_error("Invalid packed JSON: " + path)
				quit(7)
				return
			if path.contains("/localization/") and not ResourceLoader.exists(path):
				push_error("Localization not visible to ResourceLoader: " + path)
				quit(8)
				return
			print("VERIFY_JSON " + path)
	print("PCK_VERIFY_OK %d/%d" % [expected.size(), expected.size()])
	quit(0)

func _list_resources(root: String) -> Array[String]:
	var paths: Array[String] = []
	var dir := DirAccess.open(root)
	if dir == null:
		return paths
	for file in dir.get_files():
		paths.append(root.path_join(file))
	for subdir in dir.get_directories():
		paths.append_array(_list_resources(root.path_join(subdir)))
	return paths
