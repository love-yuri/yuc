<script setup lang="ts">
const props = defineProps<{ title: string }>();
const emit = defineEmits<{ toggle: [] }>();
</script>

<template>
  <HBox class="gap-2">
    <Label>{{ title }}</Label>
    <Button @click="emit('toggle')">切换</Button>
  </HBox>
</template>
