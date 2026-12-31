"""Checks the built libraries: python scripts/check.py <WorkDir>

Reads the PE, ELF and Mach-O files under <WorkDir>/out and the upstream headers under <WorkDir>/src (the checkouts of
build-windows.ps1). Every function the headers declare for a platform must be exported and nothing else may be; only
libraries every machine of the platform has may be asked for; the signature of a macOS library must match its contents.
"""
import glob
import hashlib
import os
import re
import struct
import sys

ALLOWED = {
	'win-x64': {'KERNEL32.dll', 'USER32.dll', 'GDI32.dll', 'SHELL32.dll'},
	'linux-x64': {'libc.so.6', 'libm.so.6', 'libdl.so.2', 'libpthread.so.0', 'librt.so.1', 'ld-linux-x86-64.so.2'},
}
FILES = {
	'win-x64': {'glfw': 'glfw3.dll', 'vma': 'vma.dll', 'shaderc': 'shaderc_shared.dll'},
	'linux-x64': {'glfw': 'libglfw3.so', 'vma': 'libvma.so', 'shaderc': 'libshaderc_shared.so'},
	'osx-arm64': {'glfw': 'libglfw3.dylib', 'vma': 'libvma.dylib', 'shaderc': 'libshaderc_shared.dylib'},
}
# The blocks of glfw3native.h compiled into each platform's library.
NATIVE = {
	'win-x64': r'glfw(GetWin32\w+|GetWGL\w+|GetEGL\w+|GetOSMesa\w+)',
	'linux-x64': r'glfw(GetX11\w+|SetX11\w+|GetGLX\w+|GetWayland\w+|GetEGL\w+|GetOSMesa\w+)',
	'osx-arm64': r'glfw(GetCocoa\w+|GetNSGL\w+|GetEGL\w+|GetOSMesa\w+)',
}


def string_at(data, offset):
	return data[offset:data.index(b'\0', offset)].decode()


def read_pe(data):
	pe, = struct.unpack_from('<I', data, 0x3C)
	count, = struct.unpack_from('<H', data, pe + 6)
	size, = struct.unpack_from('<H', data, pe + 20)
	optional = pe + 24
	directories = [struct.unpack_from('<II', data, optional + 112 + 8 * i) for i in range(16)]
	sections = [struct.unpack_from('<IIII', data, optional + size + 40 * i + 8) for i in range(count)]

	def offset(address):
		for virtual_size, virtual, raw_size, raw in sections:
			if virtual <= address < virtual + max(virtual_size, raw_size):
				return address - virtual + raw
		raise ValueError(hex(address))

	table = offset(directories[0][0])
	names = offset(struct.unpack_from('<I', data, table + 32)[0])
	exports = [string_at(data, offset(struct.unpack_from('<I', data, names + 4 * i)[0])) for i in range(struct.unpack_from('<I', data, table + 24)[0])]
	needed = []
	for directory, step, field in ((1, 20, 12), (13, 32, 4)):
		if directories[directory][0]:
			at = offset(directories[directory][0])
			while struct.unpack_from('<I', data, at + field)[0]:
				needed.append(string_at(data, offset(struct.unpack_from('<I', data, at + field)[0])))
				at += step
	debug = 'debug directory' if directories[6][0] and b'RSDS' in data else ''
	return exports, needed, debug


def read_elf(data):
	table, = struct.unpack_from('<Q', data, 0x28)
	entry, count = struct.unpack_from('<HH', data, 0x3A)
	sections = [struct.unpack_from('<IIQQQQIIQQ', data, table + entry * i) for i in range(count)]
	exports, needed, versions = [], [], set()
	for name, kind, flags, address, offset, size, link, info, align, each in sections:
		if kind == 11:
			strings = sections[link][4]
			for i in range(1, size // 24):
				at, how, other, section, value, length = struct.unpack_from('<IBBHQQ', data, offset + 24 * i)
				if section and how >> 4:
					exports.append(string_at(data, strings + at))
		elif kind == 6:
			strings = sections[link][4]
			needed += [string_at(data, strings + v) for t, v in struct.iter_unpack('<qQ', data[offset:offset + size]) if t == 1]
		elif kind == 0x6FFFFFFE:
			strings = sections[link][4]
			versions |= set(re.findall(rb'GLIBC_[0-9.]+', data[strings:strings + sections[link][5]]))
	newest = max(versions, key=lambda v: [int(n) for n in v[6:].split(b'.')]).decode()
	return exports, needed, 'asks for ' + newest


def read_macho(data):
	magic, cpu, _, kind, count, _, _, _ = struct.unpack_from('<8I', data, 0)
	assert magic == 0xFEEDFACF and cpu == 0x0100000C and kind == 6, 'not an arm64 dylib'
	at, exports, needed, notes, segments, symbols, dynamic = 32, [], [], [], None, None, None
	signature = None
	for _ in range(count):
		command, size = struct.unpack_from('<II', data, at)
		if command in (0xC, 0x80000018, 0x8000001F):
			needed.append(string_at(data, at + struct.unpack_from('<I', data, at + 8)[0]))
		elif command == 0xD:
			notes.append('id ' + string_at(data, at + struct.unpack_from('<I', data, at + 8)[0]))
		elif command == 0x32:
			minimum = struct.unpack_from('<I', data, at + 12)[0]
			notes.append('macOS %d.%d' % (minimum >> 16, minimum >> 8 & 255))
		elif command == 0x2:
			symbols = struct.unpack_from('<IIII', data, at + 8)
		elif command == 0x1D:
			signature = struct.unpack_from('<II', data, at + 8)
		at += size
	for i in range(symbols[1]):
		string, kind, section, _, _ = struct.unpack_from('<IBBHQ', data, symbols[0] + 16 * i)
		if kind & 0x01 and not kind & 0x10 and not kind & 0xE0 and kind & 0x0E != 0:
			exports.append(string_at(data, symbols[2] + string)[1:])
	assert signature, 'not signed'
	notes.append(check_signature(data, *signature))
	return exports, needed, ', '.join(notes)


def check_signature(data, start, size):
	"""The code directory's hashes against the file's pages: what the kernel of an Apple silicon machine asks for."""
	magic, _, count = struct.unpack_from('>III', data, start)
	assert magic == 0xFADE0CC0
	for i in range(count):
		slot, offset = struct.unpack_from('>II', data, start + 12 + 8 * i)
		if slot != 0:
			continue
		at = start + offset
		magic, _, version, flags, hashes, _, _, slots, limit, hash_size, hash_type, _, page = struct.unpack_from('>9I4B', data, at)
		assert magic == 0xFADE0C02 and hash_type == 2 and hash_size == 32
		assert limit == start, 'the signature covers %d of %d bytes' % (limit, start)
		assert slots == (limit + (1 << page) - 1) >> page
		for n in range(slots):
			covered = data[n << page:min((n + 1) << page, limit)]
			assert hashlib.sha256(covered).digest() == data[at + hashes + 32 * n:at + hashes + 32 * n + 32], 'page %d differs from its hash' % n
		return 'signature valid (%d pages, %s)' % (slots, 'ad hoc' if flags & 2 else 'flags %x' % flags)
	raise AssertionError('no code directory')


def declared(source, library, platform):
	def read(pattern):
		path, = glob.glob(os.path.join(source, pattern))
		text = open(path, encoding='utf-8').read()
		return re.sub(r'/\*.*?\*/', '', re.sub(r'//[^\n]*', '', text), flags=re.S)

	if library == 'glfw':
		names = set(re.findall(r'GLFWAPI[^;(]*?\b(glfw\w+)\s*\(', read('glfw-*/include/GLFW/glfw3.h')))
		native = set(re.findall(r'GLFWAPI[^;(]*?\b(glfw\w+)\s*\(', read('glfw-*/include/GLFW/glfw3native.h')))
		return names | {n for n in native if re.fullmatch(NATIVE[platform], n)}
	if library == 'shaderc':
		return set(re.findall(r'SHADERC_EXPORT[^;(]*?\b(shaderc_\w+)\s*\(', read('shaderc-*/libshaderc/include/shaderc/shaderc.h')))
	names = set(re.findall(r'VMA_CALL_POST\s+(vma\w+)\s*\(', read('vma-*/include/vk_mem_alloc.h')))
	# Only for a build with the volk loader's header; the Win32 pair only on Windows.
	names.discard('vmaImportVulkanFunctionsFromVolk')
	return names if platform == 'win-x64' else {n for n in names if 'Win32' not in n}


def main():
	work = sys.argv[1]
	failed = False
	for platform, libraries in FILES.items():
		for library, file in libraries.items():
			path = os.path.join(work, 'out', platform, file)
			if not os.path.exists(path):
				print('%s/%s: missing' % (platform, file))
				failed = True
				continue
			data = open(path, 'rb').read()
			exports, needed, notes = {'win-x64': read_pe, 'linux-x64': read_elf, 'osx-arm64': read_macho}[platform](data)
			names = declared(os.path.join(work, 'src'), library, platform)
			if platform == 'osx-arm64':
				# Weak definitions of C++'s operator new and delete (_Zn*, _Zd*) in the C++ runtime Zig links in, which its linker
				# cannot hide, and the two names every library has.
				exports = [e for e in exports if not re.match(r'_Z[nd][aw]|_Zd[al]P|__dso_handle$|_mh_dylib_header$', e)]
			missing, extra = sorted(names - set(exports)), sorted(set(exports) - names)
			if platform in ALLOWED:
				unusual = sorted(set(needed) - ALLOWED[platform])
			else:
				unusual = sorted(n for n in needed if not n.startswith(('/usr/lib/', '/System/Library/Frameworks/')))
			ok = not missing and not extra and not unusual and notes != 'debug directory'
			failed |= not ok
			print('%s/%s: %s, %d of %d declared functions, needs %s%s' % (platform, file, 'ok' if ok else 'FAILED', len(names) - len(missing), len(names),
				', '.join(sorted(set(needed))), '; ' + notes if notes else ''))
			for what, found in (('missing', missing), ('not in the headers', extra), ('unusual dependency', unusual)):
				if found:
					print('  %s: %s' % (what, ', '.join(found)))
	sys.exit(1 if failed else 0)


if __name__ == '__main__':
	main()
