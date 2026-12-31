"""Writes licenses/*.txt out of the checkouts of build-windows.ps1: python scripts/licenses.py <WorkDir>

Run it when versions.env changes. Upstream's texts are copied as they are; what covers files that are in none of the
libraries (documentation, scripts, tests) is left out.
"""
import glob
import html
import os
import re
import sys
import textwrap

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


def main():
	source = os.path.join(sys.argv[1], 'src')
	versions = dict(line.strip().split('=', 1) for line in open(os.path.join(HERE, 'versions.env'), encoding='utf-8') if re.match(r'[A-Z]', line))

	def read(pattern):
		path, = glob.glob(os.path.join(source, pattern))
		return open(path, encoding='utf-8-sig').read().replace('\r\n', '\n')

	def write(file, name, key, version, libraries, *texts):
		head = '%s %s\n%s, commit %s\nIn %s.\n' % (name, version, versions[key + '_URL'], versions[key + '_COMMIT'], libraries)
		rule = '\n' + '=' * 80 + '\n\n'
		with open(os.path.join(HERE, 'licenses', file), 'w', encoding='utf-8', newline='\n') as f:
			f.write(head + rule + rule.join(textwrap.dedent(t).strip('\n').rstrip() + '\n' for t in texts))

	# GLFW: its own license, that of the gamepad mappings and of the Wayland protocols its Linux library is generated from.
	mappings = read('glfw-*/src/mappings.h')
	mappings = mappings[mappings.index('// All gamepad mappings'):mappings.index('const char* _glfwDefaultMappings')]
	mappings = re.sub(r'(?m)^// ?', '', mappings)
	holders, terms = [], None
	for path in sorted(glob.glob(os.path.join(source, 'glfw-*/deps/wayland/*.xml'))):
		text = html.unescape(textwrap.dedent(re.search(r'<copyright>\n?(.*?)</copyright>', open(path, encoding='utf-8').read(), re.S)[1]))
		at = text.index('Permission is hereby granted')
		holders += [line.strip() for line in text[:at].splitlines() if line.strip() and line.strip() not in holders]
		words = ' '.join(text[at:].split())
		# The same MIT terms in every file, wrapped differently.
		terms = terms or (words, text[at:])
		assert words == terms[0], path
	wayland = 'The Linux library holds code generated from the Wayland protocol descriptions (deps/wayland):\n\n' + '\n'.join(holders) + '\n\n' + terms[1]
	write('GLFW.txt', 'GLFW', 'GLFW', versions['GLFW_TAG'], 'glfw3 (win-x64, linux-x64, osx-arm64)', read('glfw-*/LICENSE.md'), mappings, wayland)

	write('VulkanMemoryAllocator.txt', 'Vulkan Memory Allocator', 'VMA', versions['VMA_TAG'], 'vma (win-x64, linux-x64, osx-arm64)', read('vma-*/LICENSE.txt'))

	shared = 'shaderc_shared (win-x64, linux-x64, osx-arm64)'
	write('shaderc.txt', 'shaderc', 'SHADERC', versions['SHADERC_TAG'], shared, read('shaderc-*/LICENSE'))

	glslang = read('glslang-*/LICENSE.txt')
	rule = '-' * 80 + '\n'
	first = glslang.index(rule + 'GPL 3 with special bison exception\n')
	last = glslang.index('END OF TERMS AND CONDITIONS', glslang.index('Bison Exception', first))
	last = glslang.index(rule, last)
	bison = glslang[glslang.index('As a special exception, you may create a larger work', first):glslang.index('This special exception was added', first)]
	glslang = (glslang[:first] + rule + 'GPL 3 with special bison exception\n' + rule
		+ '\nCovers only the Bison parser skeleton in glslang_tab.cpp, which is part of the library under this exception (the text of\n'
		+ 'the GPL, which then does not apply to it, is in upstream\'s LICENSE.txt):\n\n' + bison + '\n' + glslang[last:])
	write('glslang.txt', 'glslang', 'GLSLANG', re.search(r'(?m)^## (\d+\.\d+\.\d+)', read('glslang-*/CHANGES.md'))[1], shared, glslang)

	tools = read('spirv-tools-*/LICENSE')
	write('SPIRV-Tools.txt', 'SPIRV-Tools', 'SPIRV_TOOLS', re.search(r'(?m)^(v\d+\.\d+\S*)', read('spirv-tools-*/CHANGES'))[1], shared, tools[:tools.index('=' * 80)])

	headers = read('spirv-headers-*/LICENSE')
	write('SPIRV-Headers.txt', 'SPIRV-Headers', 'SPIRV_HEADERS', '(headers)', shared, headers[:headers.index('\n---\n')])


if __name__ == '__main__':
	main()
