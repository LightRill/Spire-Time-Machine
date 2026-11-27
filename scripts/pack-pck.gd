extends SceneTree

var files: Dictionary = {}

func _init() -> void:
	var args := OS.get_cmdline_user_args()
	if args.size() != 1:
		push_error("Expected output PCK path")
		quit(1)
		return
	if not _collect("res://SpireTimeMachine") or files.is_empty():
		push_error("Unable to enumerate mod resources")
		quit(2)
		return
	var inventory_path: String = get_script().resource_path.get_base_dir().path_join("pck-files.txt")
	var expected := FileAccess.get_file_as_string(inventory_path).strip_edges().split("\n", false)
	if files.size() != expected.size():
		push_error("Expected %d resources but found %d" % [expected.size(), files.size()])
		quit(3)
		return
	var packer := PCKPacker.new()
	var err := packer.pck_start(args[0])
	if err != OK:
		push_error("Cannot start pack: %s" % error_string(err))
		quit(4)
		return
	for entry in expected:
		var path := "res://SpireTimeMachine/" + entry.strip_edges()
		if not files.erase(path):
			push_error("Missing or duplicate resource: " + path)
			quit(5)
			return
		err = packer.add_file(path, path)
		if err != OK:
			push_error("Cannot add %s: %s" % [path, error_string(err)])
			quit(6)
			return
	err = packer.flush()
	if err != OK:
		push_error("Cannot flush pack: %s" % error_string(err))
		quit(7)
		return
	print("Packed %d files into %s" % [expected.size(), args[0]])
	quit(0)

func _collect(root: String) -> bool:
	var dir := DirAccess.open(root)
	if dir == null or dir.list_dir_begin() != OK:
		push_error("Cannot enumerate " + root)
		return false
	var entry := dir.get_next()
	while entry != "":
		var path := root.path_join(entry)
		if dir.is_link(entry):
			push_error("Linked resource is not supported: " + path)
			return false
		if dir.current_is_dir():
			if not _collect(path):
				return false
		elif not entry.ends_with(".import") and not entry.ends_with(".uid"):
			if files.has(path):
				push_error("Duplicate resource: " + path)
				return false
			files[path] = true
		entry = dir.get_next()
	dir.list_dir_end()
	return true
