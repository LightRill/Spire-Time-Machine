extends SceneTree

func _init() -> void:
	var user_args := OS.get_cmdline_user_args()
	if user_args.size() < 1:
		push_error("Usage: godot --headless --path <proj> --script pack-pck.gd -- <output.pck>")
		quit(1)
		return

	var output_path := user_args[0]
	var packer := PCKPacker.new()
	var err := packer.pck_start(output_path)
	if err != OK:
		push_error("Failed to start PCK at %s (err=%d)" % [output_path, err])
		quit(2)
		return

	var count := _add_dir_recursive(packer, "res://SpireTimeMachine")
	err = packer.flush(true)
	if err != OK:
		push_error("Failed to flush PCK (err=%d)" % err)
		quit(3)
		return

	print("Packed %d files into %s" % [count, output_path])
	quit(0)

func _add_dir_recursive(packer: PCKPacker, res_dir: String) -> int:
	var dir := DirAccess.open(res_dir)
	if dir == null:
		return 0
	var count := 0
	dir.list_dir_begin()
	var entry := dir.get_next()
	while entry != "":
		if not entry.begins_with("."):
			var full_res := res_dir + "/" + entry
			if dir.current_is_dir():
				count += _add_dir_recursive(packer, full_res)
			else:
				var add_err := packer.add_file(full_res, full_res)
				if add_err != OK:
					push_error("Failed to add %s (err=%d)" % [full_res, add_err])
				else:
					count += 1
		entry = dir.get_next()
	dir.list_dir_end()
	return count
